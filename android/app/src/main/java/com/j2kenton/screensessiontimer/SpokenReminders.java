package com.j2kenton.screensessiontimer;

import android.content.Context;
import android.media.AudioAttributes;
import android.os.Handler;
import android.os.Looper;
import android.speech.tts.TextToSpeech;
import android.speech.tts.Voice;

import java.util.Locale;
import java.util.Set;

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
        if (engine == null || status != TextToSpeech.SUCCESS) return;
        Voice voice = engine.getVoice();
        if (!isInstalled(voice) || !voice.getLocale().getLanguage().equals(Locale.ENGLISH.getLanguage())) {
            Set<Voice> voices = engine.getVoices();
            if (voices == null) return;
            voice = null;
            for (Voice candidate : voices) {
                if (Locale.ENGLISH.getLanguage().equals(candidate.getLocale().getLanguage()) && isInstalled(candidate)) {
                    voice = candidate;
                    break;
                }
            }
        }
        if (voice == null || engine.setVoice(voice) != TextToSpeech.SUCCESS) return;
        engine.setAudioAttributes(new AudioAttributes.Builder()
                .setUsage(AudioAttributes.USAGE_ASSISTANCE_ACCESSIBILITY)
                .setContentType(AudioAttributes.CONTENT_TYPE_SPEECH).build());
        ready = true;
    }

    private static boolean isInstalled(Voice voice) {
        return voice != null && !voice.isNetworkConnectionRequired()
                && (voice.getFeatures() == null || !voice.getFeatures().contains(TextToSpeech.Engine.KEY_FEATURE_NOT_INSTALLED));
    }

    boolean speak(String message) {
        return ready && engine.speak(message, TextToSpeech.QUEUE_FLUSH, null,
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
