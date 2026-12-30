using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

// How much of its own time each bonus language has used, and the short notice
// a child gets on coming back to premium once that time is out. Everything else
// (games, and videos in a language the parent did not add) is premium and
// shares the session and daily limits, which are kept elsewhere; this class only
// needs to know whether that time is out. A bonus language whose time is used up
// does not stop the video: it is premium from then on, and the caller passes it
// as Premium. Android mirrors this in LanguageTime.java.
//
// A language's time belongs to the turn, like the session limit: it comes back
// after a five-minute break or with a new turn. The caller stops it coming back
// once the daily limit is used up (or while the session limit is off, when
// there are no turns), and then it comes back the next day.
internal sealed class LanguageTime
{
    public const string Premium = "premium";
    // Back on premium with no time left: this long to switch before sleep.
    public const double NoticeSeconds = 120;
    // The notice is shared by the whole turn, so switching back and forth does
    // not earn a new one each time. It comes back one second for every five
    // spent on something that does have time left.
    private const double NoticeRefill = 1.0 / 5;
    // After a sleep there is at least this long to switch, or a video still
    // open at wake would put the PC straight back to sleep.
    private const double NoticeAfterSleep = 30;
    // This long on a bonus language after premium time ran out means the child
    // did switch. Coming back to premium then gets the notice, not the rest of
    // the session or daily buffer.
    private const double SwitchedSeconds = 10;
    private const double MissedTicks = 5;

    private readonly string path;
    private readonly Dictionary<string, double> used = new Dictionary<string, double>();
    private DateTime date;
    private double notice = NoticeSeconds, switchedFor;
    private string playing = "";
    private bool wasOut, sleptSinceNotice, renewDue, started, dirty;
    private double previous, idleSince, lastSave;
    private long arrivals, turns;

    // The time was given back on this update; for the log.
    public bool Renewed { get; private set; }

    public LanguageTime(string path, DateTime? utcNow = null)
    {
        this.path = path;
        if (path == null || !File.Exists(path)) return;
        try
        {
            string[] lines = File.ReadAllLines(path);
            long noticeMs, switchedMs, savedTicks;
            if (lines.Length < 5 || !DateTime.TryParseExact(lines[0], "yyyyMMdd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out date) || !Int64.TryParse(lines[1], out noticeMs)
                || !Int64.TryParse(lines[2], out switchedMs) || !Int64.TryParse(lines[3], out savedTicks))
            {
                date = default(DateTime);
                SettingsProblems.Report(path, "each language's time starts from zero");
                return;
            }
            notice = Math.Max(0, Math.Min(NoticeSeconds, noticeMs / 1000.0));
            switchedFor = Math.Max(0, switchedMs / 1000.0);
            // As with the turn: interrupted mid-video for half an hour or more,
            // the next one starts fresh. Any other time closed is not a break.
            double away = ((utcNow ?? DateTime.UtcNow) - new DateTime(Math.Max(0, Math.Min(DateTime.MaxValue.Ticks, savedTicks)))).TotalSeconds;
            renewDue = lines[4] == "playing" && away >= TimerRules.InterruptionKeepSeconds;
            for (int index = 5; index < lines.Length; index++)
            {
                string[] fields = lines[index].Split('=');
                long ms;
                if (fields.Length == 2 && Int64.TryParse(fields[1], out ms) && ms > 0) used[fields[0]] = ms / 1000.0;
            }
        }
        catch (IOException) { SettingsProblems.Report(path, "each language's time starts from zero"); }
        catch (UnauthorizedAccessException) { SettingsProblems.Report(path, "each language's time starts from zero"); }
    }

    // Seconds left, or null for a language with no limit.
    public double? Remaining(string code, FreeLanguages languages)
    {
        int minutes = languages.Limit(code);
        if (minutes == 0) return null;
        double spent;
        used.TryGetValue(code, out spent);
        return Math.Max(0, minutes * 60 - spent);
    }

    // It had a limit and that is spent, so its videos use premium time.
    public bool UsedUp(string code, FreeLanguages languages)
    {
        double? remaining = Remaining(code, languages);
        return remaining.HasValue && remaining.Value <= 0;
    }

    // The languages worth switching to, in the parent's order.
    public List<string> WithTimeLeft(FreeLanguages languages)
    {
        var left = new List<string>();
        if (!languages.Enabled) return left;
        foreach (string code in languages.Codes)
            if (!UsedUp(code, languages)) left.Add(code);
        return left;
    }

    // Of several bonus videos playing at once, the one to charge: the one with
    // the least time left, so an unlimited one cannot shelter a limited one, or
    // one that is used up and so premium.
    public string Charged(ICollection<string> codes, FreeLanguages languages)
    {
        string charged = "";
        double least = Double.MaxValue;
        foreach (string code in codes)
        {
            double remaining = Remaining(code, languages) ?? Double.MaxValue;
            if (charged == "" || remaining < least) { charged = code; least = remaining; }
        }
        return charged;
    }

    // now: "" (nothing), Premium, or a bonus language code. premiumOut: the
    // session or daily limit has been reached. mayRenew: a break gives the time
    // back. Returns the limit that applies to this video, or null when it is
    // unlimited or premium time is still being counted elsewhere. A language's
    // last moment is still its own; UsedUp is true from then on.
    public LimitNotice Update(string now, FreeLanguages languages, bool premiumOut, bool mayRenew,
        DateTime today, double monotonic, DateTime? utcNow = null)
    {
        Renewed = false;
        double gap = started ? Math.Max(0, monotonic - previous) : 0;
        bool missed = gap > MissedTicks;
        double elapsed = now == playing && !missed ? Math.Min(2, gap) : 0;
        // Only a later day counts, so setting the clock back earns nothing.
        if (today.Date > date)
        {
            bool first = date == default(DateTime);
            date = today.Date;
            dirty = true;
            if (!first) Renew();
        }
        if (missed && playing != "" && gap >= TimerRules.InterruptionKeepSeconds) renewDue = true;
        if (now == "")
        {
            if (playing != "" || !started) idleSince = monotonic;
            if (monotonic - idleSince >= TimerRules.BreakSeconds) renewDue = true;
        }
        else if (started && playing == "" && monotonic - idleSince >= TimerRules.BreakSeconds) renewDue = true;
        if (renewDue && mayRenew) Renew();
        // A break only counts when it ends or is under way; one that could not
        // give the time back does not do so later, in the middle of a video.
        if (now != "") renewDue = false;

        bool bonus = now != "" && now != Premium;
        if (bonus && elapsed > 0)
        {
            double spent;
            used.TryGetValue(now, out spent);
            used[now] = spent + elapsed;
            dirty = true;
        }
        if (!premiumOut) switchedFor = 0;
        else if (bonus) switchedFor += elapsed;

        double? left = bonus ? Remaining(now, languages) : null;
        bool isOut = now == Premium && premiumOut && switchedFor >= SwitchedSeconds;
        if (isOut)
        {
            if (!wasOut || missed)
            {
                arrivals++;
                if (sleptSinceNotice) { notice = Math.Max(notice, NoticeAfterSleep); sleptSinceNotice = false; }
            }
            else notice = Math.Max(0, notice - elapsed);
            dirty |= elapsed > 0;
        }
        else if (now != "" && notice < NoticeSeconds)
        {
            notice = Math.Min(NoticeSeconds, notice + elapsed * NoticeRefill);
            dirty |= elapsed > 0;
        }

        // Saved as playing or idle, and when, which decides what a restart
        // means. Premium counts too: a restart after half an hour of it is not
        // half an hour away.
        dirty |= used.Count > 0 && ((now == "") != (playing == "") || (now != "" && elapsed > 0));
        bool changed = now != playing || isOut != wasOut || !started;
        started = true;
        previous = monotonic;
        playing = now;
        wasOut = isOut;
        if (dirty && (changed || Renewed || monotonic - lastSave >= 5)) Save(monotonic, utcNow);

        // One warning sequence per arrival on premium without time, and one per
        // language while it still has some.
        if (isOut) return new LimitNotice(LimitKind.Language, arrivals, 0, notice, NoticeSeconds);
        return left.HasValue ? new LimitNotice(LimitKind.Language,
            -(turns * 1000 + languages.Codes.IndexOf(now) + 1), Math.Max(0.001, left.Value), 0, NoticeSeconds) : null;
    }

    // The PC was sent to sleep because the notice ran out.
    public void Slept() { sleptSinceNotice = true; }

    // A new turn: every language has its full time again.
    public void Renew()
    {
        renewDue = sleptSinceNotice = wasOut = false;
        if (used.Count == 0 && notice == NoticeSeconds && switchedFor == 0) return;
        Renewed = used.Count > 0;
        used.Clear();
        notice = NoticeSeconds;
        switchedFor = 0;
        turns++;
        dirty = true;
    }

    public void Save(double monotonic, DateTime? utcNow = null)
    {
        if (!dirty) return;
        lastSave = monotonic;
        if (path != null)
        {
            var lines = new List<string> {
                date.ToString("yyyyMMdd", CultureInfo.InvariantCulture), Milliseconds(notice), Milliseconds(switchedFor),
                (utcNow ?? DateTime.UtcNow).Ticks.ToString(CultureInfo.InvariantCulture), playing == "" ? "idle" : "playing"
            };
            foreach (var pair in used) lines.Add(pair.Key + "=" + Milliseconds(pair.Value));
            DailyUsage.Write(path, lines.ToArray());
        }
        dirty = false;
    }

    private static string Milliseconds(double seconds)
    {
        return ((long)(seconds * 1000)).ToString(CultureInfo.InvariantCulture);
    }
}

internal static class TimerRules
{
    // A break this long starts a fresh turn; back sooner, the turn carries on.
    public const double BreakSeconds = 5 * 60;
    // A turn interrupted mid-play (the PC slept, or the timer crashed or
    // restarted) carries on if it comes back within this long; after a
    // longer interruption the next turn starts fresh.
    public const double InterruptionKeepSeconds = 30 * 60;
}

// What the countdown and the spoken reminder say about a language's own time,
// about carrying on with premium time after it, or about premium time that has
// run out after switching away from it.
internal sealed class LanguageMessage
{
    public string Heading, Message, Hint = "", Spoken;

    // name: the bonus language playing, or for premium what is playing ("premium
    // languages" or "Roblox"). usedUp: the bonus language that is premium because
    // its own time ran out, or "". others: the languages that still have time.
    public static LanguageMessage For(LimitNotice limit, string name, string usedUp,
        ICollection<string> others, bool premiumLeft)
    {
        int seconds = (int)Math.Ceiling(limit.Remaining);
        string clock = String.Format("{0:00}:{1:00}", seconds / 60, seconds % 60);
        string elsewhere = FreeLanguages.Either(others);
        if (!limit.Grace)
        {
            string hint = premiumLeft ? "After that, it will use premium time."
                : elsewhere == "" ? "After that, it’s time to stop."
                : "After that, switch to a video in " + elsewhere + ".";
            return new LanguageMessage { Heading = name + "  " + clock, Message = name + " time left", Hint = hint,
                Spoken = name + " time will be up in " + Words(seconds) + ". " + hint };
        }
        string action = elsewhere == "" ? "The computer will sleep"
            : (usedUp == "" ? "Switch back" : "Switch") + " to a video in " + elsewhere + ", or the computer will sleep";
        return new LanguageMessage {
            Heading = usedUp != "" ? "No time left"
                : name == "premium languages" ? "No premium time left" : "No time left for " + name,
            Message = seconds == 0 ? "Computer is going to sleep" : action + " in " + clock,
            Spoken = "You don’t have any time left for " + (usedUp == "" ? "" : usedUp + " or ") + name + ". "
                + (seconds == 0 ? "The computer will go to sleep now." : action + " in " + Words(seconds) + ".")
        };
    }

    // A bonus language's own time ran out and the video carries on. premium: the
    // seconds left of the session or daily limit, whichever ends first, or null
    // when neither is on.
    public static LanguageMessage Continues(string name, double? premium)
    {
        // The countdown is narrow, so it says it in fewer words.
        string heading = name + " used up", usedUp = name + " time is used up";
        if (!premium.HasValue)
            return new LanguageMessage { Heading = heading, Message = "You can keep watching",
                Spoken = usedUp + ". You can keep watching. It counts as premium time now." };
        return new LanguageMessage { Heading = heading, Message = heading + ". Now on premium time",
            Spoken = usedUp + ". You can keep watching, but it now uses your premium time. You have "
                + Words((int)Math.Ceiling(premium.Value / 60) * 60) + " of premium time left." };
    }

    private static string Words(int seconds)
    {
        int minutes = seconds / 60, rest = seconds % 60;
        string text = minutes == 0 ? "" : minutes + (minutes == 1 ? " minute" : " minutes");
        if (rest == 0 && minutes > 0) return text;
        return (text == "" ? "" : text + " and ") + rest + (rest == 1 ? " second" : " seconds");
    }
}
