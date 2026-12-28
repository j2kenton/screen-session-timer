package com.j2kenton.screensessiontimer;

import java.util.ArrayList;
import java.util.Arrays;
import java.util.Collections;
import java.util.HashMap;
import java.util.HashSet;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Set;
import java.util.TreeMap;
import java.util.TreeSet;

/**
 * Bonus languages have their own time, or no limit, apart from the premium
 * time that games and every other language share (see LanguageTime). They were
 * called free languages before they could have a limit; the classes, the saved
 * keys and the permissions a parent has granted keep that name.
 *
 * Optional Android bonus-language detection: pure logic, no Android types, so
 * it can be unit-tested. Signals come from two opt-in sources (visible
 * captions/on-screen text via a dedicated accessibility service, and media
 * session titles via notification access). The text itself is only ever
 * passed through here in memory; callers keep just the verdict and its
 * reason category. Anything unknown counts as usual: a language is only
 * reported on positive evidence, never guessed.
 */
final class FreeLanguage {
    enum Source { CAPTIONS, ON_SCREEN_TEXT, MEDIA_TITLE }

    /** Media source only: playing, but the title shows no language we know. */
    static final String TITLE_UNRECOGNISED = "?";
    /** Media source only: playing, but the app gives no title. */
    static final String NO_TITLE = "-";

    /**
     * One detection observation. language "" means "looked, found nothing";
     * for the media source it means nothing is playing.
     */
    static final class Signal {
        final String app;
        final String language;
        final Source source;
        final long at;

        Signal(String app, String language, Source source, long at) {
            this.app = app;
            this.language = language == null ? "" : language;
            this.source = source;
            this.at = at;
        }
    }

    /** A bonus-language verdict for one app, with the reason a parent can audit. */
    static final class Verdict {
        final String app;
        final String language;
        final Source source;

        Verdict(String app, String language, Source source) {
            this.app = app;
            this.language = language;
            this.source = source;
        }

        String reason() {
            String name = languageName(language);
            switch (source) {
                case CAPTIONS: return name + " captions detected";
                case ON_SCREEN_TEXT: return name + " on-screen text detected";
                default: return name + " title detected";
            }
        }
    }

    // How long a signal stays believable without a refresh. Captions come
    // and go between lines, so theirs outlasts a quiet stretch; a media
    // title is polled every couple of seconds, so it expires sooner.
    static final long TEXT_SIGNAL_MS = 45_000;
    static final long MEDIA_SIGNAL_MS = 15_000;

    /** Video apps bonus languages can apply to by default. Games never do. */
    static final List<String> DEFAULT_APPS = Collections.unmodifiableList(Arrays.asList(
            "com.google.android.youtube", "com.google.android.apps.youtube.kids",
            "com.netflix.mediaclient", "com.disney.disneyplus"));

    /**
     * Languages detection can actually recognise: distinctive scripts from
     * any visible text, plus Latin-script languages from caption wording.
     */
    static final List<String> OFFERED_CODES = Collections.unmodifiableList(Arrays.asList(
            "he", "ar", "ru", "el", "hy", "ka", "hi", "bn", "ta", "th", "ko", "ja", "zh",
            "es", "fr", "de", "pt", "it", "nl"));

    private FreeLanguage() { }

    /** Primary subtag only ("he-IL" -> "he"); legacy Hebrew "iw" -> "he". */
    static String normalize(String tag) {
        if (tag == null) return "";
        String primary = tag.trim().toLowerCase(Locale.ROOT).split("[-_]")[0];
        if (!primary.matches("[a-z]{2,3}")) return "";
        return primary.equals("iw") ? "he" : primary;
    }

    static Set<String> parseCodes(String stored) {
        Set<String> codes = new TreeSet<>();
        if (stored != null) {
            for (String part : stored.split(",")) {
                String code = normalize(part);
                if (!code.isEmpty()) codes.add(code);
            }
        }
        return codes;
    }

    static String formatCodes(Set<String> codes) {
        return String.join(",", new TreeSet<>(codes));
    }

    // Same script table as chrome/playback.js, so both platforms read
    // visible text the same way. Latin-script languages return "" here.
    private static final Object[][] SCRIPTS = {
            {"he", new int[][]{{0x0590, 0x05FF}}},
            {"ar", new int[][]{{0x0600, 0x06FF}, {0x0750, 0x077F}}},
            {"ru", new int[][]{{0x0400, 0x04FF}}},
            {"el", new int[][]{{0x0370, 0x03FF}}},
            {"hy", new int[][]{{0x0530, 0x058F}}},
            {"ka", new int[][]{{0x10A0, 0x10FF}}},
            {"hi", new int[][]{{0x0900, 0x097F}}},
            {"bn", new int[][]{{0x0980, 0x09FF}}},
            {"ta", new int[][]{{0x0B80, 0x0BFF}}},
            {"th", new int[][]{{0x0E00, 0x0E7F}}},
            {"ko", new int[][]{{0xAC00, 0xD7AF}}},
            {"ja", new int[][]{{0x3040, 0x30FF}}},
            {"zh", new int[][]{{0x4E00, 0x9FFF}}},
    };

    /**
     * The language of the dominant distinctive script in text, or "".
     * Requires at least minChars characters in that script and that it is
     * at least half of all distinctive-script characters, so a stray word
     * in another script (a channel name, a UI label) cannot label a video.
     */
    static String languageFromText(String text, int minChars) {
        if (text == null || text.isEmpty()) return "";
        String best = "";
        int bestCount = 0;
        int total = 0;
        for (Object[] script : SCRIPTS) {
            int count = 0;
            for (int i = 0; i < text.length(); i++) {
                int c = text.charAt(i);
                for (int[] range : (int[][]) script[1]) {
                    if (c >= range[0] && c <= range[1]) { count++; break; }
                }
            }
            total += count;
            if (count > bestCount) { bestCount = count; best = (String) script[0]; }
        }
        if (bestCount < minChars || bestCount * 2 < total) return "";
        return best;
    }

    // Caption wording for Latin-script languages: common function words.
    // Three different ones must appear, and the winner must beat the
    // runner-up, so a name or loanword cannot label a video.
    private static final Map<String, Set<String>> CAPTION_WORDS = new HashMap<>();
    static {
        CAPTION_WORDS.put("es", words("el la los las un una unos unas de del en y que es no se lo por con para como más pero su al"));
        CAPTION_WORDS.put("fr", words("le la les un une des de du en et que est ne se pas pour avec sur qui dans au aux ce il elle nous vous"));
        CAPTION_WORDS.put("de", words("der die das den dem ein eine einen einem und ist nicht es von zu mit sich des auf für ist im dem nicht ein eine als auch es an werden aus er hat dass sie nach wird bei einer um am sind noch wie einem über einen so zum haben nur oder aber vor einer bis mehr durch man sein war ich"));
        CAPTION_WORDS.put("pt", words("o a os as um uma uns umas de do da dos das em e que é não se por com para como mais mas ao ele ela"));
        CAPTION_WORDS.put("it", words("il lo la i gli le un uno una di del della in e che è non si per con come più ma su al lui lei"));
        CAPTION_WORDS.put("nl", words("de het een van ik te dat die in een hij het niet zijn is wel op aan met als voor had er maar om hem door over ze uit der aan"));
    }

    private static Set<String> words(String list) {
        return new HashSet<>(Arrays.asList(list.split(" ")));
    }

    /** Language from caption text: distinctive script first, then wording. */
    static String languageFromCaptions(String text) {
        String script = languageFromText(text, 4);
        if (!script.isEmpty()) return script;
        if (text == null || text.isEmpty()) return "";
        Set<String> seen = new HashSet<>();
        for (String word : text.toLowerCase(Locale.ROOT).split("[^\\p{L}]+")) {
            if (!word.isEmpty()) seen.add(word);
        }
        String best = "";
        int bestCount = 0;
        int secondCount = 0;
        for (Map.Entry<String, Set<String>> entry : CAPTION_WORDS.entrySet()) {
            int count = 0;
            for (String word : seen) if (entry.getValue().contains(word)) count++;
            if (count > bestCount) { secondCount = bestCount; bestCount = count; best = entry.getKey(); }
            else if (count > secondCount) secondCount = count;
        }
        return bestCount >= 3 && bestCount > secondCount ? best : "";
    }

    /**
     * What a look at the caption area says: a language, "" when the captions
     * are now clearly in something else, or null when it says nothing new (no
     * line showing, or a line too short to tell) and the last answer stands
     * until it expires. Otherwise every gap between two lines would flip the
     * timer between counting and not counting.
     */
    static String captionUpdate(String text, String previous) {
        String language = languageFromCaptions(text);
        if (!language.isEmpty()) return language;
        int letters = 0;
        for (int i = 0; i < text.length(); i++) if (Character.isLetter(text.charAt(i))) letters++;
        // A line with no Hebrew in it is not Hebrew. Wording is less certain:
        // a short Spanish line may simply have too few common words.
        boolean script = !previous.isEmpty() && !CAPTION_WORDS.containsKey(previous);
        return letters >= 4 && script ? "" : null;
    }

    /** What a playing title says; never "", which means nothing is playing. */
    static String titleLanguage(String title) {
        if (title == null || title.trim().isEmpty()) return NO_TITLE;
        String language = languageFromText(title, 3);
        return language.isEmpty() ? TITLE_UNRECOGNISED : language;
    }

    /**
     * Combines the latest signal per source into one verdict for an app.
     * A source's newest signal replaces its older one. Expired signals and
     * languages/apps the parent did not choose are premium.
     * Captions are the strongest evidence, then the playing title. Text
     * elsewhere on screen is used only while something plays without a title:
     * suggestions, comments and the app's own Hebrew interface sit around an
     * English video too, and must not relabel it. When the app reports that
     * nothing is playing (browsing, paused), it counts.
     */
    static Verdict verdict(String app, List<Signal> signals, long now,
            boolean enabled, Set<String> codes, Set<String> apps) {
        if (!enabled || app == null || codes.isEmpty() || !apps.contains(app)) return null;
        Map<Source, Signal> latest = new HashMap<>();
        for (Signal signal : signals) {
            if (!app.equals(signal.app)) continue;
            Signal previous = latest.get(signal.source);
            if (previous == null || signal.at >= previous.at) latest.put(signal.source, signal);
        }
        Signal media = latest.get(Source.MEDIA_TITLE);
        String playing = media == null || now - media.at > MEDIA_SIGNAL_MS ? null : media.language;
        if ("".equals(playing)) return null;
        for (Source source : Source.values()) {
            Signal signal = latest.get(source);
            if (signal == null) continue;
            if (source == Source.ON_SCREEN_TEXT && !NO_TITLE.equals(playing)) continue;
            long lifetime = source == Source.MEDIA_TITLE ? MEDIA_SIGNAL_MS : TEXT_SIGNAL_MS;
            if (now - signal.at > lifetime) continue;
            if (codes.contains(signal.language)) return new Verdict(app, signal.language, source);
        }
        return null;
    }

    static String languageName(String code) {
        String name = new Locale(code).getDisplayLanguage(Locale.ENGLISH);
        return name == null || name.isEmpty() ? code : name;
    }

    /**
     * The chosen languages that can be detected with the access the parent
     * has given: Latin-script ones are only recognised from captions, which
     * needs the reader. Naming any other would promise time that runs out.
     */
    static Set<String> detectable(Set<String> codes, boolean reader, boolean titles) {
        Set<String> found = new TreeSet<>();
        for (String code : codes)
            if (reader || (titles && !CAPTION_WORDS.containsKey(code))) found.add(code);
        return found;
    }

    /**
     * The ending for a warning that premium time is running out. The caller
     * passes the languages that still have time left. Bedtime and a parent's
     * stop apply to every video, so their warnings never carry it.
     */
    static String switchHint(Set<String> codes) {
        return codes.isEmpty() ? "" : "To keep watching, switch to a video in " + either(codes, false) + ".";
    }

    /** The same, for a warning that comes too late to switch before the phone locks. */
    static String afterLockHint(Set<String> codes) {
        return codes.isEmpty() ? "" : "After that, you can still watch videos in " + either(codes, false) + ".";
    }

    /** "Hebrew", "Hebrew or Spanish", "Hebrew, Spanish or any premium language". */
    static String either(Set<String> codes, boolean premium) {
        List<String> names = new ArrayList<>();
        for (String code : new TreeSet<>(codes)) names.add(languageName(code));
        if (premium) names.add("any premium language");
        if (names.isEmpty()) return "";
        String last = names.remove(names.size() - 1);
        return names.isEmpty() ? last : String.join(", ", names) + " or " + last;
    }

    /**
     * Where the minutes start once a parent chooses to limit a language. Until
     * then every bonus language is unlimited.
     */
    static final int DEFAULT_MINUTES = 30;

    /** "Hebrew 30 min, Spanish unlimited", for the panel and the usage log. */
    static String describe(Map<String, Integer> languages) {
        List<String> parts = new ArrayList<>();
        for (Map.Entry<String, Integer> language : new TreeMap<>(languages).entrySet())
            parts.add(languageName(language.getKey())
                    + (language.getValue() == 0 ? " unlimited" : " " + language.getValue() + " min"));
        return String.join(", ", parts);
    }

    /**
     * Minutes for each chosen language, 0 for no limit. A language with no
     * saved limit is unlimited, which is what every language chosen before
     * limits existed was, and stays.
     */
    static Map<String, Integer> parseLimits(Set<String> codes, String stored) {
        Map<String, Integer> limits = new TreeMap<>();
        for (String code : codes) limits.put(code, 0);
        if (stored == null) return limits;
        for (String part : stored.split(",")) {
            String[] fields = part.split("=");
            if (fields.length != 2 || !limits.containsKey(fields[0])) continue;
            try {
                limits.put(fields[0], Math.max(0, Math.min(TimerSession.MAX_MINUTES, Integer.parseInt(fields[1]))));
            } catch (NumberFormatException ignored) { }
        }
        return limits;
    }

    static String formatLimits(Map<String, Integer> limits) {
        List<String> parts = new ArrayList<>();
        for (Map.Entry<String, Integer> limit : new TreeMap<>(limits).entrySet())
            if (limit.getValue() > 0) parts.add(limit.getKey() + "=" + limit.getValue());
        return String.join(",", parts);
    }

    static Set<String> defaultApps() {
        return new LinkedHashSet<>(DEFAULT_APPS);
    }
}
