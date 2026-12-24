package com.j2kenton.screensessiontimer;

import java.util.ArrayList;
import java.util.List;

/**
 * In-memory hand-off between the opt-in detection services and TimerService.
 * Only verdicts live here (app, language, source, time) — never the text a
 * verdict was read from. Nothing is persisted; a restart starts counted.
 */
final class FreeLanguageSignals {
    private static final List<FreeLanguage.Signal> SIGNALS = new ArrayList<>();

    private FreeLanguageSignals() { }

    static synchronized void report(FreeLanguage.Signal signal) {
        boolean changed = true;
        for (FreeLanguage.Signal existing : SIGNALS) {
            if (existing.app.equals(signal.app) && existing.source == signal.source
                    && existing.language.equals(signal.language)) changed = false;
        }
        SIGNALS.removeIf(existing -> existing.app.equals(signal.app)
                && existing.source == signal.source);
        SIGNALS.add(signal);
        if (!changed) return;
        TimerService service = TimerService.connected();
        if (service != null) service.freeLanguageSignalChanged();
    }

    static synchronized List<FreeLanguage.Signal> snapshot() {
        return new ArrayList<>(SIGNALS);
    }

    /** The app's current language for a source, or "" when there is none. */
    static synchronized String language(String app, FreeLanguage.Source source) {
        for (FreeLanguage.Signal signal : SIGNALS)
            if (signal.app.equals(app) && signal.source == source) return signal.language;
        return "";
    }

    /** Another video started: what was read off the last one no longer applies. */
    static synchronized void clearText(String app) {
        SIGNALS.removeIf(signal -> signal.app.equals(app)
                && signal.source != FreeLanguage.Source.MEDIA_TITLE);
    }

    static synchronized void clear() {
        SIGNALS.clear();
    }
}
