using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;

internal sealed class FamilyLink
{
    public readonly byte[] NetworkKey, ParentKey;
    public readonly string DeviceId, Name;

    private FamilyLink(byte[] networkKey, byte[] parentKey, string deviceId, string name = "")
    {
        NetworkKey = networkKey;
        ParentKey = parentKey;
        DeviceId = deviceId;
        Name = name;
    }

    public string Code { get { return Convert.ToBase64String(NetworkKey); } }
    public string DisplayName { get { return Name == "" ? "Windows " + DeviceId : Name; } }

    public FamilyLink WithName(string name)
    {
        return new FamilyLink(NetworkKey, ParentKey, DeviceId, FamilyWire.NormalizeName(name));
    }

    public FamilyLink WithPassphrase(string passphrase)
    {
        return new FamilyLink(NetworkKey, FamilyWire.ParentKey(NetworkKey, passphrase), DeviceId, Name);
    }

    public static FamilyLink Create(string code, string passphrase)
    {
        byte[] networkKey;
        try { networkKey = String.IsNullOrWhiteSpace(code) ? FamilyWire.RandomBytes(32) : Convert.FromBase64String(code.Trim()); }
        catch (FormatException) { throw new ArgumentException("Enter a valid family code."); }
        if (networkKey.Length != 32) throw new ArgumentException("Enter a valid family code.");
        return new FamilyLink(networkKey, FamilyWire.ParentKey(networkKey, passphrase),
            BitConverter.ToString(FamilyWire.RandomBytes(3)).Replace("-", ""));
    }

    public static FamilyLink Load(string path)
    {
        if (!File.Exists(path)) return null;
        var bytes = ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser);
        string[] fields = Encoding.ASCII.GetString(bytes).Split(' ');
        if (fields.Length != 3 && fields.Length != 4) throw new InvalidDataException("Invalid family link.");
        byte[] networkKey = Convert.FromBase64String(fields[0]), parentKey = Convert.FromBase64String(fields[1]);
        if (networkKey.Length != 32 || parentKey.Length != 32 || !FamilyWire.DeviceId(fields[2]))
            throw new InvalidDataException("Invalid family link.");
        string name = fields.Length == 4 ? FamilyWire.DecodeName(fields[3]) : "";
        return new FamilyLink(networkKey, parentKey, fields[2], name);
    }

    public void Save(string path)
    {
        string nameField = Name == "" ? "" : " " + FamilyWire.EncodeName(Name);
        byte[] bytes = Encoding.ASCII.GetBytes(Code + " " + Convert.ToBase64String(ParentKey) + " " + DeviceId + nameField);
        File.WriteAllBytes(path + ".tmp", ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser));
        if (File.Exists(path)) File.Replace(path + ".tmp", path, null);
        else File.Move(path + ".tmp", path);
    }
}

internal static class FamilyWire
{
    public const int DiscoveryPort = 48261, TimerPort = 48260, Timeout = 4000;

    public static string NormalizeName(string name)
    {
        name = name.Trim();
        if (name.Length > 48 || new UTF8Encoding(false, true).GetByteCount(name) > 144
            || System.Text.RegularExpressions.Regex.IsMatch(name, @"[\p{Cc}\u2028\u2029]"))
            throw new ArgumentException("Use a single-line name of up to 48 characters.");
        return name;
    }

    public static string EncodeName(string name) { return Convert.ToBase64String(Encoding.UTF8.GetBytes(name)); }

    public static string DecodeName(string value)
    {
        return NormalizeName(new UTF8Encoding(false, true).GetString(Convert.FromBase64String(value)));
    }

    public static byte[] RandomBytes(int count)
    {
        var bytes = new byte[count];
        using (var random = RandomNumberGenerator.Create()) random.GetBytes(bytes);
        return bytes;
    }

    public static byte[] ParentKey(byte[] networkKey, string passphrase)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(passphrase);
        if (passphrase.Length < 12 || bytes.Length > 128)
            throw new ArgumentException("Use a family passphrase of at least 12 characters and at most 128 UTF-8 bytes.");
        using (var derive = new Rfc2898DeriveBytes(Convert.ToBase64String(bytes), networkKey, 600000, HashAlgorithmName.SHA256))
            return derive.GetBytes(32);
    }

    public static string Token() { return Convert.ToBase64String(RandomBytes(32)); }

    public static string Digest(byte[] bytes)
    {
        using (var sha = SHA256.Create()) return Convert.ToBase64String(sha.ComputeHash(bytes));
    }

    public static string Sign(byte[] key, string line)
    {
        using (var hmac = new HMACSHA256(key))
            return Convert.ToBase64String(hmac.ComputeHash(Encoding.ASCII.GetBytes(line)));
    }

    public static bool Matches(string first, string second)
    {
        if (first.Length != second.Length) return false;
        int difference = 0;
        for (int i = 0; i < first.Length; i++) difference |= first[i] ^ second[i];
        return difference == 0;
    }

    public static bool Verify(byte[] key, string text, out string payload)
    {
        int split = text.LastIndexOf(' ');
        payload = split < 0 ? "" : text.Substring(0, split);
        return split >= 0 && Matches(Sign(key, payload), text.Substring(split + 1));
    }

    public static bool DeviceId(string value)
    {
        return System.Text.RegularExpressions.Regex.IsMatch(value, "^[A-F0-9]{6}$");
    }

    public static bool Local(IPAddress address)
    {
        byte[] b = address.GetAddressBytes();
        return b.Length == 4 && (b[0] == 10 || b[0] == 127 || (b[0] == 192 && b[1] == 168)
            || (b[0] == 172 && b[1] >= 16 && b[1] <= 31));
    }

    public static void Write(Stream stream, string line)
    {
        byte[] bytes = Encoding.ASCII.GetBytes(line + "\n");
        stream.Write(bytes, 0, bytes.Length);
        stream.Flush();
    }

    public static string Read(Stream stream)
    {
        var line = new StringBuilder();
        var timeout = Stopwatch.StartNew();
        while (line.Length < 256 && timeout.ElapsedMilliseconds < Timeout)
        {
            int c = stream.ReadByte();
            if (c == 10) return line.ToString();
            if (c < 32 || c > 126) break;
            line.Append((char)c);
        }
        throw new InvalidDataException("Invalid family network message.");
    }
}

internal sealed class FamilyDevice
{
    public readonly IPAddress Address;
    public readonly string Identity, Fingerprint;
    public string Name { get; private set; }
    public FamilyStatus Status { get; private set; }

    public FamilyDevice(IPAddress address, string name, string fingerprint)
    {
        Address = address;
        Identity = Name = name;
        Fingerprint = fingerprint;
        Status = FamilyStatus.Unknown;
    }

    public void Update(string reply)
    {
        var fields = reply.Split(' ');
        if (fields.Length != 5 || fields[0] != "SST1" || fields[1] != "STATUS") return;
        FamilyStatus status = FamilyStatus.Parse(fields[2], fields[3]);
        if (status == null) return;
        string name = FamilyWire.DecodeName(fields[4]);
        if (name != "") Name = name;
        Status = status;
    }
}

internal sealed class FamilyStatus
{
    public static readonly FamilyStatus Unknown = new FamilyStatus("UNKNOWN");
    public readonly string State;
    public readonly int Seconds;

    public FamilyStatus(string state, int seconds = -1) { State = state; Seconds = seconds; }

    public bool Active { get { return State == "ACTIVE"; } }
    public bool CanEdit { get { return State != "IDLE" && State != "DISABLED"; } }

    public string Label
    {
        get
        {
            switch (State)
            {
                case "ACTIVE": return "Active";
                case "PAUSED": return "Paused";
                case "IDLE": return "Idle";
                case "DISABLED": return "Disabled";
                default: return "Status unavailable";
            }
        }
    }

    public string TimeLeft
    {
        get
        {
            if (Seconds < 0) return "—";
            if (Seconds == 0) return "Time’s up";
            return Seconds >= 3600 ? String.Format("{0}:{1:00}:{2:00}", Seconds / 3600, Seconds / 60 % 60, Seconds % 60)
                : String.Format("{0}:{1:00}", Seconds / 60, Seconds % 60);
        }
    }

    public static FamilyStatus Parse(string state, string time)
    {
        int seconds;
        if (state == "ACTIVE" || state == "PAUSED")
            return Int32.TryParse(time, NumberStyles.None, CultureInfo.InvariantCulture, out seconds) && seconds <= 86400
                ? new FamilyStatus(state, seconds) : null;
        return time == "-1" && (state == "IDLE" || state == "DISABLED" || state == "UNKNOWN")
            ? new FamilyStatus(state) : null;
    }
}

internal sealed class FamilyNetwork : IDisposable
{
    private readonly FamilyLink link;
    private readonly Func<int, string> apply;
    private readonly Func<string> stopNow;
    private readonly Func<FamilyStatus> readStatus;
    private readonly Action<string> log;
    private readonly X509Certificate2 certificate;
    private readonly string fingerprint;
    private readonly TcpListener listener;
    private readonly UdpClient discovery;
    private readonly object throttle = new object();
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private long nextAttempt;
    private int clients;
    private volatile bool closed;

    public FamilyNetwork(FamilyLink link, Func<int, string> apply, Action<string> log, Func<FamilyStatus> readStatus = null,
        Func<string> stopNow = null)
    {
        this.link = link;
        this.apply = apply;
        this.stopNow = stopNow;
        this.log = log;
        this.readStatus = readStatus;
        // Take the ports first: a retry while they are busy then costs almost
        // nothing, because creating the certificate is the slow part.
        listener = new TcpListener(IPAddress.Any, FamilyWire.TimerPort);
        try
        {
            listener.Start(8);
            discovery = new UdpClient(FamilyWire.DiscoveryPort);
            using (var rsa = RSA.Create(2048))
            {
                var request = new CertificateRequest("CN=Screen Session Timer", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                using (var generated = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1)))
                    certificate = new X509Certificate2(generated.Export(X509ContentType.Pfx));
            }
            fingerprint = FamilyWire.Digest(certificate.RawData);
        }
        catch
        {
            listener.Stop();
            if (discovery != null) discovery.Close();
            if (certificate != null) certificate.Dispose();
            throw;
        }
        new Thread(Advertise) { IsBackground = true }.Start();
        new Thread(Accept) { IsBackground = true }.Start();
    }

    private void Advertise()
    {
        var source = new IPEndPoint(IPAddress.Any, 0);
        try
        {
            while (!closed)
            {
                byte[] packet = discovery.Receive(ref source);
                string payload;
                if (packet.Length > 256 || !FamilyWire.Local(source.Address)
                    || !FamilyWire.Verify(link.NetworkKey, Encoding.ASCII.GetString(packet), out payload)) continue;
                var fields = payload.Split(' ');
                if (fields.Length != 3 || fields[0] != "SST1" || fields[1] != "FIND" || fields[2].Length != 44) continue;
                string reply = "SST1 HERE " + fields[2] + " Windows " + link.DeviceId + " " + fingerprint;
                byte[] bytes = Encoding.ASCII.GetBytes(reply + " " + FamilyWire.Sign(link.NetworkKey, reply));
                try { discovery.Send(bytes, bytes.Length, source); }
                catch (SocketException error) { if (!closed) log("Could not send a family discovery reply: " + error.Message); }
            }
        }
        catch (SocketException error) { if (!closed) log("Family discovery: " + error.Message); }
        catch (ObjectDisposedException) { }
    }

    private void Accept()
    {
        try
        {
            while (!closed)
            {
                TcpClient client = listener.AcceptTcpClient();
                if (!FamilyWire.Local(((IPEndPoint)client.Client.RemoteEndPoint).Address))
                {
                    client.Dispose();
                    continue;
                }
                if (Interlocked.Increment(ref clients) > 4)
                {
                    Interlocked.Decrement(ref clients);
                    client.Dispose();
                    continue;
                }
                ThreadPool.QueueUserWorkItem(delegate { Serve(client); });
            }
        }
        catch (SocketException error) { if (!closed) log("Family listener: " + error.Message); }
        catch (ObjectDisposedException) { }
    }

    private void Serve(TcpClient client)
    {
        try
        {
            using (client)
            using (var stream = new SslStream(client.GetStream()))
            {
                client.ReceiveTimeout = client.SendTimeout = FamilyWire.Timeout;
                stream.AuthenticateAsServer(certificate, false, SslProtocols.Tls12, false);
                string challenge = FamilyWire.Token();
                FamilyWire.Write(stream, "SST1 CHALLENGE " + challenge);
                string[] request = FamilyWire.Read(stream).Split(' ');
                if (request.Length == 3 && request[0] == "SST1" && request[1] == "STATUS")
                {
                    if (closed || !FamilyWire.Matches(FamilyWire.Sign(link.NetworkKey, "SST1 STATUS " + challenge), request[2])) return;
                    var status = readStatus == null ? FamilyStatus.Unknown : readStatus();
                    FamilyWire.Write(stream, "SST1 STATUS " + status.State + " " + status.Seconds.ToString(CultureInfo.InvariantCulture)
                        + " " + FamilyWire.EncodeName(link.DisplayName));
                    return;
                }
                int minutes = 0;
                bool checking = request.Length == 3 && request[0] == "SST1" && request[1] == "CHECK";
                // STOP is the immediate cutoff. It carries no arguments and is
                // authorised by exactly the same parent-key proof as SET, so a
                // device that can set time can stop this one; there is no
                // separate permission. Older builds do not recognise STOP and
                // simply close the connection, so the sender gets no
                // confirmation and nothing is queued for later.
                bool stopping = request.Length == 3 && request[0] == "SST1" && request[1] == "STOP";
                bool setting = request.Length == 4 && request[0] == "SST1" && request[1] == "SET"
                    && Int32.TryParse(request[2], NumberStyles.None, CultureInfo.InvariantCulture, out minutes)
                    && minutes >= 0 && minutes <= 1440;
                if (!checking && !setting && !stopping) return;
                string proofInput = "SST1 " + request[1] + " " + challenge + (setting ? " " + request[2] : "");

                string result;
                lock (throttle)
                {
                    if (clock.ElapsedMilliseconds < nextAttempt) result = "WAIT";
                    else if (!FamilyWire.Matches(FamilyWire.Sign(link.ParentKey, proofInput), request[request.Length - 1]))
                    {
                        nextAttempt = clock.ElapsedMilliseconds + 2000;
                        result = "DENIED";
                    }
                    else result = null;
                }
                FamilyWire.Write(stream, result ?? (closed ? "UNAVAILABLE" : checking ? "VERIFIED"
                    : stopping ? (stopNow == null ? "UNAVAILABLE" : stopNow()) : apply(minutes)));
            }
        }
        catch (IOException) { }
        catch (InvalidDataException) { }
        catch (SocketException) { }
        catch (AuthenticationException) { }
        catch (ObjectDisposedException) { }
        catch (Win32Exception) { }
        catch (CryptographicException) { }
        finally { Interlocked.Decrement(ref clients); }
    }

    public static List<FamilyDevice> Find(FamilyLink link)
    {
        var devices = new List<FamilyDevice>();
        var seen = new HashSet<string>();
        string nonce = FamilyWire.Token();
        string payload = "SST1 FIND " + nonce;
        byte[] query = Encoding.ASCII.GetBytes(payload + " " + FamilyWire.Sign(link.NetworkKey, payload));
        using (var udp = new UdpClient(0))
        {
            udp.EnableBroadcast = true;
            udp.Client.ReceiveTimeout = 350;
            Broadcast(udp, query);
            var clock = Stopwatch.StartNew();
            var source = new IPEndPoint(IPAddress.Any, 0);
            while (clock.ElapsedMilliseconds < 1300)
            {
                try
                {
                    byte[] packet = udp.Receive(ref source);
                    string reply;
                    if (packet.Length > 256 || !FamilyWire.Local(source.Address)
                        || !FamilyWire.Verify(link.NetworkKey, Encoding.ASCII.GetString(packet), out reply)) continue;
                    var fields = reply.Split(' ');
                    if (fields.Length != 6 || fields[0] != "SST1" || fields[1] != "HERE" || fields[2] != nonce
                        || (fields[3] != "Windows" && fields[3] != "Android") || !FamilyWire.DeviceId(fields[4])
                        || fields[4] == link.DeviceId || fields[5].Length != 44 || !seen.Add(fields[5])) continue;
                    devices.Add(new FamilyDevice(source.Address, fields[3] + " " + fields[4], fields[5]));
                }
                catch (SocketException error) { if (error.SocketErrorCode != SocketError.TimedOut) throw; }
            }
        }
        return devices;
    }

    public static List<FamilyDevice> FindWithStatus(FamilyLink link)
    {
        var devices = Find(link);
        System.Threading.Tasks.Parallel.ForEach(devices, new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = 4 }, device => {
            try { device.Update(Request(device, link.NetworkKey, "STATUS", "", 1600)); }
            catch (AuthenticationException) { }
            catch (IOException) { }
            catch (InvalidDataException) { }
            catch (SocketException) { }
            catch (Win32Exception) { }
            catch (ArgumentException) { }
            catch (FormatException) { }
        });
        devices.Sort((left, right) => left.Status.Active == right.Status.Active
            ? StringComparer.CurrentCultureIgnoreCase.Compare(left.Name, right.Name) : left.Status.Active ? -1 : 1);
        return devices;
    }

    private static void Broadcast(UdpClient udp, byte[] query)
    {
        var destinations = new HashSet<IPAddress> { IPAddress.Broadcast };
        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (adapter.OperationalStatus != OperationalStatus.Up || adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            foreach (var entry in adapter.GetIPProperties().UnicastAddresses)
            {
                if (!FamilyWire.Local(entry.Address) || entry.IPv4Mask == null) continue;
                byte[] address = entry.Address.GetAddressBytes(), mask = entry.IPv4Mask.GetAddressBytes();
                for (int i = 0; i < address.Length; i++) address[i] |= (byte)~mask[i];
                destinations.Add(new IPAddress(address));
            }
        }
        SocketException failure = null;
        bool sent = false;
        foreach (var address in destinations)
        {
            try
            {
                udp.Send(query, query.Length, new IPEndPoint(address, FamilyWire.DiscoveryPort));
                sent = true;
            }
            catch (SocketException unavailable) { failure = unavailable; }
        }
        if (!sent && failure != null) throw failure;
    }

    public static string Set(FamilyLink link, FamilyDevice device, int minutes)
    {
        return Request(device, link.ParentKey, "SET", " " + minutes.ToString(CultureInfo.InvariantCulture));
    }

    public static string Stop(FamilyLink link, FamilyDevice device)
    {
        return Request(device, link.ParentKey, "STOP", "");
    }

    public static string CheckNearby(FamilyLink link)
    {
        string result = "UNAVAILABLE";
        List<FamilyDevice> devices;
        try { devices = Find(link); }
        catch (SocketException) { return result; }
        foreach (var device in devices)
        {
            try
            {
                string reply = Request(device, link.ParentKey, "CHECK", "");
                if (reply == "VERIFIED") return reply;
                if (reply == "DENIED") result = reply;
                else if (reply == "WAIT" && result != "DENIED") result = reply;
            }
            catch (AuthenticationException) { }
            catch (IOException) { }
            catch (InvalidDataException) { }
            catch (SocketException) { }
            catch (Win32Exception) { }
        }
        return result;
    }

    private static string Request(FamilyDevice device, byte[] key, string operation, string arguments, int timeout = FamilyWire.Timeout)
    {
        using (var client = new TcpClient())
        {
            var connection = client.BeginConnect(device.Address, FamilyWire.TimerPort, null, null);
            using (var signal = connection.AsyncWaitHandle)
                if (!signal.WaitOne(timeout)) return "UNAVAILABLE";
            client.EndConnect(connection);
            client.ReceiveTimeout = client.SendTimeout = timeout;
            using (var tls = new SslStream(client.GetStream(), false, (sender, cert, chain, errors) =>
                cert != null && FamilyWire.Matches(FamilyWire.Digest(cert.GetRawCertData()), device.Fingerprint)))
            {
                tls.AuthenticateAsClient("Screen Session Timer", null, SslProtocols.Tls12, false);
                var fields = FamilyWire.Read(tls).Split(' ');
                if (fields.Length != 3 || fields[0] != "SST1" || fields[1] != "CHALLENGE" || fields[2].Length != 44)
                    return "UNAVAILABLE";
                string proof = FamilyWire.Sign(key, "SST1 " + operation + " " + fields[2] + arguments);
                FamilyWire.Write(tls, "SST1 " + operation + arguments + " " + proof);
                return FamilyWire.Read(tls);
            }
        }
    }

    public void Dispose()
    {
        closed = true;
        listener.Stop();
        discovery.Close();
        certificate.Dispose();
    }
}
