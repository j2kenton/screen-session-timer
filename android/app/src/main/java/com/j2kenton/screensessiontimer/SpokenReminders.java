package com.j2kenton.screensessiontimer;

import android.content.Context;
import android.media.AudioAttributes;
import android.os.Handler;
import android.os.Looper;
import android.speech.tts.TextToSpeech;
import android.speech.tts.Voice;
import android.util.Log;

import java.util.ArrayList;
import java.util.List;
import java.util.Locale;
import java.util.Set;

/**
 * Spoken reminders through the device text-to-speech engine. The voice
 * follows the device language where an installed voice offers it, falling
 * back to English and then to any installed voice; if speech is unavailable
 * at all, {@link #speak} returns false and the caller falls back to the
 * alert sound and the warning notification, so a reminder is never lost.
 */
final class SpokenReminders {
    private final Context context;
    private final Handler handler = new Handler(Looper.getMainLooper());
    private TextToSpeech engine;
    private boolean ready;
    private int requestId;

    SpokenReminders(Context context) { this.context = context; }

    void prepare() {
        if (engine != null) return;
        engine = new TextToSpeech(context, status -> handler.post(() -> onInitialized(status)));
    }

    private void onInitialized(int status) {
        if (engine == null) return;
        if (status != TextToSpeech.SUCCESS) {
            Log.w("ScreenSessionTimer", "Text-to-speech unavailable (status " + status
                    + "); reminders will use the alert sound instead");
            return;
        }
        if (!chooseVoice()) {
            Log.w("ScreenSessionTimer", "No installed text-to-speech voice for the device "
                    + "language or English; reminders will use the alert sound instead");
            return;
        }
        engine.setAudioAttributes(new AudioAttributes.Builder()
                .setUsage(AudioAttributes.USAGE_ASSISTANCE_ACCESSIBILITY)
                .setContentType(AudioAttributes.CONTENT_TYPE_SPEECH).build());
        ready = true;
    }

    private boolean chooseVoice() {
        Locale preferred = Locale.getDefault();
        List<Voice> installed = new ArrayList<>();
        Set<Voice> voices = engine.getVoices();
        if (voices != null) {
            for (Voice voice : voices) {
                if (isInstalled(voice)) installed.add(voice);
            }
        }
        if (!installed.isEmpty()) {
            List<Locale> locales = new ArrayList<>();
            for (Voice voice : installed) locales.add(voice.getLocale());
            for (int index : VoiceChoice.preferenceOrder(locales, preferred)) {
                if (engine.setVoice(installed.get(index)) == TextToSpeech.SUCCESS) return true;
            }
            return false;
        }
        // Some engines report no voice list but can still speak a language.
        return engine.setLanguage(preferred) >= TextToSpeech.LANG_AVAILABLE
                || engine.setLanguage(Locale.ENGLISH) >= TextToSpeech.LANG_AVAILABLE;
    }

    private static boolean isInstalled(Voice voice) {
        return voice != null && voice.getLocale() != null && !voice.isNetworkConnectionRequired()
                && (voice.getFeatures() == null || !voice.getFeatures().contains(TextToSpeech.Engine.KEY_FEATURE_NOT_INSTALLED));
    }

    boolean speak(String message) {
        return ready && engine != null && engine.speak(message, TextToSpeech.QUEUE_FLUSH, null,
                "screen-timer-" + ++requestId) == TextToSpeech.SUCCESS;
    }

    void stop() {
        if (engine != null) engine.stop();
    }

    void release() {
        if (engine != null) engine.shutdown();
        engine = null;
        ready = false;
    }
}
