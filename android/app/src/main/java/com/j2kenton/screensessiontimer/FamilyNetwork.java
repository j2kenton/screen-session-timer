package com.j2kenton.screensessiontimer;

import android.content.Context;
import android.content.SharedPreferences;
import android.security.keystore.KeyGenParameterSpec;
import android.security.keystore.KeyProperties;
import android.util.Log;

import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.DatagramPacket;
import java.net.DatagramSocket;
import java.net.InetAddress;
import java.net.InetSocketAddress;
import java.net.InterfaceAddress;
import java.net.NetworkInterface;
import java.net.Socket;
import java.net.SocketTimeoutException;
import java.nio.charset.StandardCharsets;
import java.nio.ByteBuffer;
import java.nio.charset.CharacterCodingException;
import java.security.GeneralSecurityException;
import java.security.KeyPairGenerator;
import java.security.KeyStore;
import java.security.MessageDigest;
import java.security.SecureRandom;
import java.security.cert.CertificateException;
import java.security.cert.X509Certificate;
import java.security.spec.ECGenParameterSpec;
import java.util.ArrayList;
import java.util.Base64;
import java.util.Collections;
import java.util.HashSet;
import java.util.List;
import java.util.Locale;
import java.util.Set;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Callable;
import java.util.concurrent.Executors;
import java.util.concurrent.RejectedExecutionException;
import java.util.concurrent.Semaphore;
import java.util.concurrent.TimeUnit;
import java.util.function.IntFunction;
import java.util.function.Supplier;

import javax.crypto.Mac;
import javax.crypto.SecretKeyFactory;
import javax.crypto.spec.PBEKeySpec;
import javax.crypto.spec.SecretKeySpec;
import javax.net.ssl.KeyManagerFactory;
import javax.net.ssl.SSLContext;
import javax.net.ssl.SSLServerSocket;
import javax.net.ssl.SSLSocket;
import javax.net.ssl.TrustManager;
import javax.net.ssl.X509TrustManager;

final class FamilyNetwork implements AutoCloseable {
    private static final int DISCOVERY_PORT = 48261;
    private static final int TIMER_PORT = 48260;
    private static final int TIMEOUT_MS = 4_000;
    private static final String ALIAS = "screen-session-timer-family-ec";
    private static final String[] TLS = {"TLSv1.2"};
    private static final SecureRandom RANDOM = new SecureRandom();

    static final class Link {
        final byte[] networkKey;
        final byte[] parentKey;
        final String deviceId;
        private final String name;

        private Link(byte[] networkKey, byte[] parentKey, String deviceId, String name) {
            this.networkKey = networkKey;
            this.parentKey = parentKey;
            this.deviceId = deviceId;
            this.name = name;
        }

        String code() { return base64(networkKey); }
        String displayName() { return name.isEmpty() ? "Android " + deviceId : name; }

        Link withName(String name) { return new Link(networkKey, parentKey, deviceId, normalizeName(name)); }

        Link withPassphrase(String passphrase) throws GeneralSecurityException {
            return new Link(networkKey, deriveKey(networkKey, passphrase), deviceId, name);
        }

        static Link create(String code, String passphrase) throws GeneralSecurityException {
            byte[] key = code.trim().isEmpty() ? randomBytes(32) : Base64.getDecoder().decode(code.trim());
            if (key.length != 32) throw new IllegalArgumentException("Enter a valid family code.");
            byte[] name = randomBytes(3);
            String id = String.format(java.util.Locale.ROOT, "%02X%02X%02X", name[0], name[1], name[2]);
            return new Link(key, deriveKey(key, passphrase), id, "");
        }

        static Link load(Context context) {
            SharedPreferences settings = prefs(context);
            String code = settings.getString("code", "");
            if (code.isEmpty()) return null;
            try {
                byte[] network = Base64.getDecoder().decode(code);
                byte[] parent = Base64.getDecoder().decode(settings.getString("verifier", ""));
                String id = settings.getString("id", "");
                String name = normalizeName(settings.getString("name", ""));
                return network.length == 32 && parent.length == 32 && validId(id) ? new Link(network, parent, id, name) : null;
            } catch (IllegalArgumentException malformed) {
                return null;
            }
        }

        boolean save(Context context) {
            return prefs(context).edit().putString("code", code()).putString("verifier", base64(parentKey))
                    .putString("id", deviceId).putString("name", name).commit();
        }

        static boolean remove(Context context) { return prefs(context).edit().clear().commit(); }

        private static SharedPreferences prefs(Context context) {
            return context.getSharedPreferences("family", Context.MODE_PRIVATE);
        }
    }

    static final class Device {
        final InetAddress address;
        final String identity;
        final String fingerprint;
        String name;
        Status status = Status.UNKNOWN;

        Device(InetAddress address, String name, String fingerprint) {
            this.address = address;
            this.identity = this.name = name;
            this.fingerprint = fingerprint;
        }

        void update(String reply) throws CharacterCodingException {
            String[] fields = reply.split(" ", -1);
            if (fields.length != 5 || !fields[0].equals("SST1") || !fields[1].equals("STATUS")) return;
            Status parsed = Status.parse(fields[2], fields[3]);
            if (parsed == null) return;
            String decoded = normalizeName(StandardCharsets.UTF_8.newDecoder().decode(ByteBuffer.wrap(
                    Base64.getDecoder().decode(fields[4]))).toString());
            if (!decoded.isEmpty()) name = decoded;
            status = parsed;
        }
    }

    static final class Status {
        static final Status UNKNOWN = new Status("UNKNOWN", -1);
        final String state;
        final int seconds;

        Status(String state, int seconds) { this.state = state; this.seconds = seconds; }

        boolean active() { return state.equals("ACTIVE"); }
        boolean canEdit() { return !state.equals("IDLE") && !state.equals("DISABLED"); }

        String label() {
            switch (state) {
                case "ACTIVE": return "Active";
                case "PAUSED": return "Paused";
                case "IDLE": return "Idle · No current turn";
                case "DISABLED": return "Disabled";
                default: return "Status unavailable";
            }
        }

        String timeLeft() {
            if (seconds < 0) return "";
            if (seconds == 0) return "Time’s up";
            return (seconds >= 3600 ? String.format(Locale.getDefault(), "%d:%02d:%02d", seconds / 3600, seconds / 60 % 60, seconds % 60)
                    : TimerSession.format(seconds * 1000L)) + " left";
        }

        static Status parse(String state, String time) {
            if (state.equals("ACTIVE") || state.equals("PAUSED")) {
                if (!time.matches("[0-9]{1,5}")) return null;
                int seconds = Integer.parseInt(time);
                return seconds <= 86400 ? new Status(state, seconds) : null;
            }
            return time.equals("-1") && (state.equals("IDLE") || state.equals("DISABLED") || state.equals("UNKNOWN"))
                    ? new Status(state, -1) : null;
        }
    }

    private final Link link;
    private final IntFunction<String> apply;
    private final Supplier<String> stopNow;
    private final Supplier<Status> readStatus;
    private final String fingerprint;
    private final SSLServerSocket listener;
    private final DatagramSocket discovery;
    private final ExecutorService workers = Executors.newFixedThreadPool(4);
    private final Semaphore connections = new Semaphore(4);
    private volatile boolean closed;
    private long nextAttempt;

    FamilyNetwork(Link link, IntFunction<String> apply, Supplier<Status> readStatus,
            Supplier<String> stopNow) throws IOException, GeneralSecurityException {
        this.link = link;
        this.apply = apply;
        this.stopNow = stopNow;
        this.readStatus = readStatus;
        KeyStore keys = KeyStore.getInstance("AndroidKeyStore");
        keys.load(null);
        if (!keys.containsAlias(ALIAS)) {
            KeyPairGenerator generator = KeyPairGenerator.getInstance(KeyProperties.KEY_ALGORITHM_EC, "AndroidKeyStore");
            generator.initialize(new KeyGenParameterSpec.Builder(ALIAS, KeyProperties.PURPOSE_SIGN)
                    .setAlgorithmParameterSpec(new ECGenParameterSpec("secp256r1"))
                    .setDigests(KeyProperties.DIGEST_NONE, KeyProperties.DIGEST_SHA256, KeyProperties.DIGEST_SHA384, KeyProperties.DIGEST_SHA512)
                    .build());
            generator.generateKeyPair();
        }
        fingerprint = digest(keys.getCertificate(ALIAS).getEncoded());
        KeyManagerFactory manager = KeyManagerFactory.getInstance(KeyManagerFactory.getDefaultAlgorithm());
        manager.init(keys, null);
        SSLContext tls = SSLContext.getInstance("TLS");
        tls.init(manager.getKeyManagers(), null, null);
        listener = (SSLServerSocket)tls.getServerSocketFactory().createServerSocket();
        try {
            listener.setReuseAddress(true);
            listener.setEnabledProtocols(TLS);
            listener.setEnabledCipherSuites(new String[] {
                    "TLS_ECDHE_ECDSA_WITH_AES_128_GCM_SHA256", "TLS_ECDHE_ECDSA_WITH_AES_256_GCM_SHA384"});
            listener.bind(new InetSocketAddress("0.0.0.0", TIMER_PORT), 8);
            discovery = new DatagramSocket(new InetSocketAddress("0.0.0.0", DISCOVERY_PORT));
        } catch (IOException | RuntimeException failed) {
            listener.close();
            throw failed;
        }
        new Thread(this::advertise, "family-discovery").start();
        new Thread(this::accept, "family-listener").start();
    }

    private void advertise() {
        try {
            while (!closed) {
                DatagramPacket packet = new DatagramPacket(new byte[257], 257);
                discovery.receive(packet);
                if (packet.getLength() > 256 || !local(packet.getAddress())) continue;
                String payload = verified(link.networkKey, packet);
                if (payload == null) continue;
                String[] fields = payload.split(" ", -1);
                if (fields.length != 3 || !fields[0].equals("SST1") || !fields[1].equals("FIND") || fields[2].length() != 44) continue;
                String response = "SST1 HERE " + fields[2] + " Android " + link.deviceId + " " + fingerprint;
                byte[] reply = signed(link.networkKey, response);
                try {
                    discovery.send(new DatagramPacket(reply, reply.length, packet.getSocketAddress()));
                } catch (IOException error) {
                    if (!closed) Log.w("ScreenSessionTimer", "Could not send a family discovery reply", error);
                }
            }
        } catch (IOException | GeneralSecurityException error) {
            if (!closed) Log.w("ScreenSessionTimer", "Family discovery unavailable", error);
        }
    }

    private void accept() {
        try {
            while (!closed) {
                SSLSocket client = (SSLSocket)listener.accept();
                if (!local(client.getInetAddress()) || !connections.tryAcquire()) {
                    client.close();
                    continue;
                }
                try { workers.execute(() -> serve(client)); }
                catch (RejectedExecutionException stopping) {
                    client.close();
                    connections.release();
                }
            }
        } catch (IOException error) {
            if (!closed) Log.w("ScreenSessionTimer", "Family network unavailable", error);
        }
    }

    private void serve(SSLSocket client) {
        try (SSLSocket socket = client) {
            socket.setSoTimeout(TIMEOUT_MS);
            socket.startHandshake();
            String challenge = token();
            write(socket.getOutputStream(), "SST1 CHALLENGE " + challenge);
            String[] request = read(socket.getInputStream()).split(" ", -1);
            if (request.length == 3 && request[0].equals("SST1") && request[1].equals("STATUS")) {
                if (closed || !matches(sign(link.networkKey, "SST1 STATUS " + challenge), request[2])) return;
                Status status = readStatus.get();
                write(socket.getOutputStream(), "SST1 STATUS " + status.state + " " + status.seconds
                        + " " + base64(link.displayName().getBytes(StandardCharsets.UTF_8)));
                return;
            }
            boolean checking = request.length == 3 && request[0].equals("SST1") && request[1].equals("CHECK");
            // STOP is the immediate cutoff. It carries no arguments and is
            // authorised by exactly the same parent-key proof as SET, so a
            // device that can set time can stop this one; there is no
            // separate permission. Older builds do not recognise STOP and
            // simply close the connection, so the sender gets no
            // confirmation and nothing is queued for later.
            boolean stopping = request.length == 3 && request[0].equals("SST1") && request[1].equals("STOP");
            boolean setting = request.length == 4 && request[0].equals("SST1") && request[1].equals("SET")
                    && request[2].matches("[0-9]{1,4}");
            if (!checking && !setting && !stopping) return;
            int minutes = setting ? Integer.parseInt(request[2]) : 0;
            if (minutes > TimerSession.MAX_MINUTES) return;
            String proofInput = "SST1 " + request[1] + " " + challenge + (setting ? " " + request[2] : "");
            String result = checkProof(proofInput, request[request.length - 1]);
            write(socket.getOutputStream(), result != null ? result : closed ? "UNAVAILABLE"
                    : checking ? "VERIFIED" : stopping ? stopNow.get() : apply.apply(minutes));
        } catch (IOException | GeneralSecurityException ignored) {
            // A peer can leave or reject a TLS connection before a request is applied.
        } finally { connections.release(); }
    }

    private synchronized String checkProof(String input, String proof) throws GeneralSecurityException {
        long now = android.os.SystemClock.elapsedRealtime();
        if (now < nextAttempt) return "WAIT";
        if (!matches(sign(link.parentKey, input), proof)) {
            nextAttempt = now + 2_000;
            return "DENIED";
        }
        return null;
    }

    static List<Device> find(Link link) throws IOException, GeneralSecurityException {
        List<Device> devices = new ArrayList<>();
        Set<String> seen = new HashSet<>();
        String nonce = token();
        byte[] query = signed(link.networkKey, "SST1 FIND " + nonce);
        try (DatagramSocket socket = new DatagramSocket()) {
            socket.setBroadcast(true);
            socket.setSoTimeout(350);
            broadcast(socket, query);
            long end = System.nanoTime() + TimeUnit.MILLISECONDS.toNanos(1_300);
            while (System.nanoTime() < end) {
                DatagramPacket packet = new DatagramPacket(new byte[257], 257);
                try { socket.receive(packet); }
                catch (SocketTimeoutException waiting) { continue; }
                if (packet.getLength() > 256 || !local(packet.getAddress())) continue;
                String payload = verified(link.networkKey, packet);
                if (payload == null) continue;
                String[] fields = payload.split(" ", -1);
                if (fields.length != 6 || !fields[0].equals("SST1") || !fields[1].equals("HERE") || !fields[2].equals(nonce)
                        || !(fields[3].equals("Windows") || fields[3].equals("Android")) || !validId(fields[4])
                        || fields[4].equals(link.deviceId) || fields[5].length() != 44 || !seen.add(fields[5])) continue;
                devices.add(new Device(packet.getAddress(), fields[3] + " " + fields[4], fields[5]));
            }
        }
        return devices;
    }

    static List<Device> findWithStatus(Link link) throws IOException, GeneralSecurityException, InterruptedException {
        List<Device> devices = find(link);
        if (devices.isEmpty()) return devices;
        ExecutorService pool = Executors.newFixedThreadPool(Math.min(devices.size(), 4));
        try {
            List<Callable<Void>> checks = new ArrayList<>();
            for (Device device : devices) checks.add(() -> {
                try { device.update(request(device, link.networkKey, "STATUS", "", 1600)); }
                catch (IOException | GeneralSecurityException | IllegalArgumentException unavailable) {
                    // Older and unreachable timers remain visible without a status.
                }
                return null;
            });
            pool.invokeAll(checks);
        } finally { pool.shutdownNow(); }
        devices.sort((left, right) -> left.status.active() == right.status.active()
                ? left.name.compareToIgnoreCase(right.name) : left.status.active() ? -1 : 1);
        return devices;
    }

    private static void broadcast(DatagramSocket socket, byte[] query) throws IOException {
        Set<InetAddress> destinations = new HashSet<>();
        destinations.add(InetAddress.getByName("255.255.255.255"));
        for (NetworkInterface adapter : Collections.list(NetworkInterface.getNetworkInterfaces())) {
            if (!adapter.isUp() || adapter.isLoopback()) continue;
            for (InterfaceAddress address : adapter.getInterfaceAddresses()) {
                if (local(address.getAddress()) && address.getBroadcast() != null) destinations.add(address.getBroadcast());
            }
        }
        IOException failure = null;
        boolean sent = false;
        for (InetAddress address : destinations) {
            try {
                socket.send(new DatagramPacket(query, query.length, address, DISCOVERY_PORT));
                sent = true;
            } catch (IOException unavailable) { failure = unavailable; }
        }
        if (!sent && failure != null) throw failure;
    }

    static String set(Link link, Device device, int minutes) throws GeneralSecurityException, IOException {
        return request(device, link.parentKey, "SET", " " + minutes);
    }

    static String stop(Link link, Device device) throws GeneralSecurityException, IOException {
        return request(device, link.parentKey, "STOP", "");
    }

    static String checkNearby(Link link) {
        String result = "UNAVAILABLE";
        List<Device> devices;
        try { devices = find(link); }
        catch (IOException | GeneralSecurityException unavailable) { return result; }
        for (Device device : devices) {
            try {
                String reply = request(device, link.parentKey, "CHECK", "");
                if (reply.equals("VERIFIED")) return reply;
                if (reply.equals("DENIED")) result = reply;
                else if (reply.equals("WAIT") && !result.equals("DENIED")) result = reply;
            } catch (IOException | GeneralSecurityException unavailable) {
                // Older or offline devices cannot confirm the passphrase during setup.
            }
        }
        return result;
    }

    private static String request(Device device, byte[] parentKey, String operation, String arguments)
            throws GeneralSecurityException, IOException {
        return request(device, parentKey, operation, arguments, TIMEOUT_MS);
    }

    private static String request(Device device, byte[] key, String operation, String arguments, int timeout)
            throws GeneralSecurityException, IOException {
        X509TrustManager pinned = new X509TrustManager() {
            @Override public X509Certificate[] getAcceptedIssuers() { return new X509Certificate[0]; }
            @Override public void checkClientTrusted(X509Certificate[] chain, String type) throws CertificateException {
                throw new CertificateException("Unexpected family client certificate");
            }
            @Override public void checkServerTrusted(X509Certificate[] chain, String type) throws CertificateException {
                try {
                    if (chain == null || chain.length != 1 || !matches(digest(chain[0].getEncoded()), device.fingerprint))
                        throw new CertificateException("The family device certificate changed.");
                } catch (GeneralSecurityException error) {
                    throw new CertificateException(error);
                }
            }
        };
        SSLContext tls = SSLContext.getInstance("TLS");
        tls.init(null, new TrustManager[] {pinned}, null);
        try (Socket transport = new Socket()) {
            transport.connect(new InetSocketAddress(device.address, TIMER_PORT), timeout);
            try (SSLSocket socket = (SSLSocket)tls.getSocketFactory().createSocket(
                    transport, device.address.getHostAddress(), TIMER_PORT, true)) {
                socket.setEnabledProtocols(TLS);
                socket.setSoTimeout(timeout);
                socket.startHandshake();
                String[] fields = read(socket.getInputStream()).split(" ", -1);
                if (fields.length != 3 || !fields[0].equals("SST1") || !fields[1].equals("CHALLENGE") || fields[2].length() != 44)
                    return "UNAVAILABLE";
                String proof = sign(key, "SST1 " + operation + " " + fields[2] + arguments);
                write(socket.getOutputStream(), "SST1 " + operation + arguments + " " + proof);
                return read(socket.getInputStream());
            }
        }
    }

    @Override public void close() {
        closed = true;
        discovery.close();
        try { listener.close(); } catch (IOException ignored) { }
        // Active requests have bounded socket timeouts and check closed before applying.
        workers.shutdown();
    }

    private static byte[] randomBytes(int count) {
        byte[] bytes = new byte[count];
        RANDOM.nextBytes(bytes);
        return bytes;
    }

    private static boolean local(InetAddress address) {
        byte[] b = address.getAddress();
        if (b.length != 4) return false;
        int first = b[0] & 255, second = b[1] & 255;
        return first == 10 || first == 127 || (first == 192 && second == 168)
                || (first == 172 && second >= 16 && second <= 31);
    }

    private static boolean validId(String id) { return id.matches("[A-F0-9]{6}"); }
    private static String normalizeName(String name) {
        name = name.trim();
        if (name.length() > 48 || !StandardCharsets.UTF_8.newEncoder().canEncode(name) || name.matches("(?s).*[\\p{Cc}\\u2028\\u2029].*"))
            throw new IllegalArgumentException("Use a single-line name of up to 48 characters.");
        return name;
    }
    private static byte[] ascii(String line) { return line.getBytes(StandardCharsets.US_ASCII); }
    private static String base64(byte[] bytes) { return Base64.getEncoder().encodeToString(bytes); }
    private static String token() { return base64(randomBytes(32)); }
    private static boolean matches(String a, String b) { return MessageDigest.isEqual(ascii(a), ascii(b)); }

    private static byte[] deriveKey(byte[] key, String passphrase) throws GeneralSecurityException {
        byte[] value = passphrase.getBytes(StandardCharsets.UTF_8);
        if (passphrase.length() < 12 || value.length > 128)
            throw new IllegalArgumentException("Use a family passphrase of at least 12 characters and at most 128 UTF-8 bytes.");
        PBEKeySpec input = new PBEKeySpec(base64(value).toCharArray(), key, 600_000, 256);
        try { return SecretKeyFactory.getInstance("PBKDF2WithHmacSHA256").generateSecret(input).getEncoded(); }
        finally { input.clearPassword(); }
    }

    private static String digest(byte[] data) throws GeneralSecurityException {
        return base64(MessageDigest.getInstance("SHA-256").digest(data));
    }

    private static String sign(byte[] key, String text) throws GeneralSecurityException {
        Mac mac = Mac.getInstance("HmacSHA256");
        mac.init(new SecretKeySpec(key, "HmacSHA256"));
        return base64(mac.doFinal(ascii(text)));
    }

    private static byte[] signed(byte[] key, String payload) throws GeneralSecurityException {
        return ascii(payload + " " + sign(key, payload));
    }

    private static String verified(byte[] key, DatagramPacket packet) throws GeneralSecurityException {
        String text = new String(packet.getData(), packet.getOffset(), packet.getLength(), StandardCharsets.US_ASCII);
        int split = text.lastIndexOf(' ');
        if (split < 0) return null;
        String payload = text.substring(0, split);
        return matches(sign(key, payload), text.substring(split + 1)) ? payload : null;
    }

    private static void write(OutputStream stream, String line) throws IOException {
        stream.write(ascii(line + "\n"));
        stream.flush();
    }

    private static String read(InputStream stream) throws IOException {
        StringBuilder line = new StringBuilder();
        long end = System.nanoTime() + TimeUnit.MILLISECONDS.toNanos(TIMEOUT_MS);
        while (line.length() < 256 && System.nanoTime() < end) {
            int c = stream.read();
            if (c == 10) return line.toString();
            if (c < 32 || c > 126) break;
            line.append((char)c);
        }
        throw new IOException("Invalid family network message.");
    }
}
