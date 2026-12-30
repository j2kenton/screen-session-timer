package com.j2kenton.screensessiontimer;

import java.util.ArrayList;
import java.util.Collection;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.TreeMap;
import java.util.TreeSet;

/**
 * How much of its own time each bonus language has used, and the short notice a
 * child gets on coming back to premium once that time is out. Everything else
 * (games, and videos in a language the parent did not add) is premium and shares
 * the session and daily limits, which are kept elsewhere; this class only needs
 * to know whether that time is out. A bonus language whose time is used up does
 * not stop the video: it is premium from then on, and the caller passes it as
 * PREMIUM. Windows mirrors this in LanguageTime.cs.
 *
 * A language's time belongs to the turn, like the session limit: it comes back
 * after a five-minute break or with a new turn. The caller stops it coming back
 * once the daily limit is used up (or while the session limit is off, when
 * there are no turns), and then it comes back the next day.
 *
 * Languages are passed as minutes by code, with 0 for no limit.
 */
final class LanguageTime {
    static final String PREMIUM = "premium";
    /** Back on premium with no time left: this long to switch before the lock. */
    static final long NOTICE_MS = 2 * TimerSession.MINUTE_MS;
    /**
     * The notice is shared by the whole turn, so switching back and forth does
     * not earn a new one each time. It comes back one second for every five
     * spent on something that does have time left.
     */
    private static final int NOTICE_REFILL = 5;
    /** After a lock there is at least this long to switch, or an open video would lock at once. */
    private static final long NOTICE_AFTER_LOCK_MS = 30_000;
    /**
     * This long on a bonus language after premium time ran out means the child
     * did switch. Coming back to premium then gets the notice, not the rest of
     * the session or daily buffer.
     */
    private static final long SWITCHED_MS = 10_000;
    private static final long MISSED_MS = 5_000;

    private final Map<String, Long> used = new TreeMap<>();
    private long day = Long.MIN_VALUE;
    private long notice = NOTICE_MS;
    private long switchedFor;
    private String playing = "";
    private boolean wasOut;
    private boolean lockedSinceNotice;
    private boolean renewDue;
    private boolean started;
    private boolean renewed;
    private boolean dirty;
    private boolean saveNow;
    private long previous;
    private long idleSince;
    private long lastSave;
    private long arrivals;
    private long turns;

    /** Saved state from {@link #save}, or null for a new install. */
    static LanguageTime restore(String saved, long wall) {
        LanguageTime time = new LanguageTime();
        if (saved == null) return time;
        try {
            String[] fields = saved.split(";");
            time.day = Long.parseLong(fields[0]);
            time.notice = Math.max(0, Math.min(NOTICE_MS, Long.parseLong(fields[1])));
            time.switchedFor = Math.max(0, Long.parseLong(fields[2]));
            // As with the turn: interrupted mid-video for half an hour or more,
            // the next one starts fresh. Any other time off is not a break.
            time.renewDue = fields[4].equals("playing")
                    && wall - Long.parseLong(fields[3]) >= TimerSession.INTERRUPTION_KEEP_MS;
            for (int i = 5; i < fields.length; i++) {
                int equals = fields[i].indexOf('=');
                time.used.put(fields[i].substring(0, equals),
                        Math.max(0, Long.parseLong(fields[i].substring(equals + 1))));
            }
            return time;
        } catch (RuntimeException unreadable) {
            return new LanguageTime();
        }
    }

    String save(long now, long wall) {
        lastSave = now;
        dirty = saveNow = false;
        StringBuilder text = new StringBuilder().append(day).append(';').append(notice).append(';')
                .append(switchedFor).append(';').append(wall).append(';')
                .append(playing.isEmpty() ? "idle" : "playing");
        for (Map.Entry<String, Long> entry : used.entrySet())
            text.append(';').append(entry.getKey()).append('=').append(entry.getValue());
        return text.toString();
    }

    boolean shouldSave() { return saveNow; }
    boolean isDirty() { return dirty; }
    /** The time was given back on the last update; for the log. */
    boolean renewed() { return renewed; }

    private static long limit(String code, Map<String, Integer> languages) {
        Integer minutes = languages.get(code);
        return minutes == null ? 0 : minutes * TimerSession.MINUTE_MS;
    }

    /** Time left, or -1 for a language with no limit. */
    long remaining(String code, Map<String, Integer> languages) {
        long limit = limit(code, languages);
        if (limit == 0) return -1;
        Long spent = used.get(code);
        return Math.max(0, limit - (spent == null ? 0 : spent));
    }

    /** It had a limit and that is spent, so its videos use premium time. */
    boolean usedUp(String code, Map<String, Integer> languages) { return remaining(code, languages) == 0; }

    /** The languages worth switching to. */
    Set<String> withTimeLeft(Map<String, Integer> languages) {
        Set<String> left = new TreeSet<>();
        for (String code : languages.keySet()) if (!usedUp(code, languages)) left.add(code);
        return left;
    }

    /**
     * Of several bonus videos playing at once, the one to charge: the one with
     * the least time left, so an unlimited one cannot shelter a limited one,
     * or one that is used up and so premium.
     */
    String charged(Collection<String> codes, Map<String, Integer> languages) {
        String charged = "";
        long least = Long.MAX_VALUE;
        for (String code : codes) {
            long remaining = remaining(code, languages);
            if (remaining < 0) remaining = Long.MAX_VALUE;
            if (charged.isEmpty() || remaining < least) { charged = code; least = remaining; }
        }
        return charged;
    }

    /**
     * what: "" (nothing), PREMIUM, or a bonus language code. premiumOut: the
     * session or daily limit has been reached. mayRenew: a break gives the time
     * back. Returns the limit that applies to this video, or null when it is
     * unlimited or premium time is still being counted elsewhere. A language's
     * last moment is still its own; {@link #usedUp} is true from then on.
     */
    LimitNotice update(String what, Map<String, Integer> languages, boolean premiumOut, boolean mayRenew,
            long today, long now) {
        renewed = false;
        long gap = started ? Math.max(0, now - previous) : 0;
        boolean missed = gap > MISSED_MS;
        long elapsed = what.equals(playing) && !missed ? Math.min(2_000, gap) : 0;
        // Only a later day counts, so setting the clock back earns nothing.
        if (today > day) {
            boolean first = day == Long.MIN_VALUE;
            day = today;
            dirty = true;
            if (!first) renew();
        }
        if (missed && !playing.isEmpty() && gap >= TimerSession.INTERRUPTION_KEEP_MS) renewDue = true;
        if (what.isEmpty()) {
            if (!playing.isEmpty() || !started) idleSince = now;
            if (now - idleSince >= TimerSession.BREAK_MS) renewDue = true;
        } else if (started && playing.isEmpty() && now - idleSince >= TimerSession.BREAK_MS) renewDue = true;
        if (renewDue && mayRenew) renew();
        // A break only counts when it ends or is under way; one that could not
        // give the time back does not do so later, in the middle of a video.
        if (!what.isEmpty()) renewDue = false;

        boolean bonus = !what.isEmpty() && !what.equals(PREMIUM);
        if (bonus && elapsed > 0) {
            used.merge(what, elapsed, Long::sum);
            dirty = true;
        }
        if (!premiumOut) switchedFor = 0;
        else if (bonus) switchedFor += elapsed;

        long left = bonus ? remaining(what, languages) : -1;
        boolean out = what.equals(PREMIUM) && premiumOut && switchedFor >= SWITCHED_MS;
        if (out) {
            if (!wasOut || missed) {
                arrivals++;
                if (lockedSinceNotice) { notice = Math.max(notice, NOTICE_AFTER_LOCK_MS); lockedSinceNotice = false; }
            } else notice = Math.max(0, notice - elapsed);
            dirty |= elapsed > 0;
        } else if (!what.isEmpty() && notice < NOTICE_MS) {
            notice = Math.min(NOTICE_MS, notice + elapsed / NOTICE_REFILL);
            dirty |= elapsed > 0;
        }

        // Saved as playing or idle, and when, which decides what a restart
        // means. Premium counts too: a restart after half an hour of it is not
        // half an hour away.
        dirty |= !used.isEmpty() && (what.isEmpty() != playing.isEmpty() || (!what.isEmpty() && elapsed > 0));
        boolean changed = !what.equals(playing) || out != wasOut || !started;
        started = true;
        previous = now;
        playing = what;
        wasOut = out;
        saveNow = dirty && (changed || renewed || now - lastSave >= 5_000);

        // One warning sequence per arrival on premium without time, and one per
        // language while it still has some.
        if (out) return new LimitNotice(LimitNotice.Kind.LANGUAGE, arrivals, 0, notice, NOTICE_MS);
        List<String> order = new ArrayList<>(languages.keySet());
        return left < 0 ? null : new LimitNotice(LimitNotice.Kind.LANGUAGE,
                -(turns * 1_000 + order.indexOf(what) + 1), Math.max(1, left), 0, NOTICE_MS);
    }

    /** App detection is off, so what plays is unknown: nothing is charged and no break begins. */
    void suspend(long now) {
        started = true;
        previous = idleSince = now;
        playing = "";
        wasOut = false;
    }

    /** The phone was locked because the notice ran out. */
    void locked() { lockedSinceNotice = true; }

    /** A new turn: every language has its full time again. */
    void renew() {
        renewDue = lockedSinceNotice = wasOut = false;
        if (used.isEmpty() && notice == NOTICE_MS && switchedFor == 0) return;
        renewed = !used.isEmpty();
        used.clear();
        notice = NOTICE_MS;
        switchedFor = 0;
        turns++;
        dirty = saveNow = true;
    }

    /** Shifts the stored day by a detected device-clock change. */
    void adjustClockChange(long dayDelta) {
        if (day != Long.MIN_VALUE) day += dayDelta;
        dirty = true;
    }
}
