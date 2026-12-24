package com.j2kenton.screensessiontimer;

import android.content.Context;

import java.io.BufferedReader;
import java.io.BufferedWriter;
import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.InputStreamReader;
import java.io.OutputStreamWriter;
import java.nio.charset.StandardCharsets;
import java.time.LocalDate;
import java.time.LocalDateTime;
import java.time.format.DateTimeFormatter;
import java.util.ArrayList;
import java.util.List;

/**
 * The persistent per-device usage log, in the app's private storage. Same
 * format and retention as Windows (UsageLog.cs): dated lines, rotation at
 * {@link #MAX_BYTES} keeping {@link #ROTATED_FILES} older files, lines older
 * than {@link #RETENTION_DAYS} dropped on rotation. The log stays on this
 * device; nothing is sent anywhere. A parent can clear it from Parent
 * controls. App names are logged; video titles, URLs and content never are.
 */
final class UsageLog {
    static final long MAX_BYTES = 512 * 1024;
    static final int ROTATED_FILES = 3;
    static final int RETENTION_DAYS = 90;
    private static final String NAME = "usage.log";
    private static final DateTimeFormatter STAMP =
            DateTimeFormatter.ofPattern("yyyy-MM-dd HH:mm:ss");
    /** The Android viewer shows and copies at most this much, newest last. */
    static final int VIEW_CHARS = 200_000;
    private static final Object GATE = new Object();
    private static LocalDate lastTrimDay;

    private UsageLog() { }

    static String format(LocalDateTime when, String message) {
        // One event per line, matching Windows.
        String flat = (message == null ? "" : message)
                .replace("\r\n", " | ").replace('\n', ' ').replace('\r', ' ');
        return STAMP.format(when) + " " + flat;
    }

    static boolean shouldRotate(long currentBytes, int incomingBytes) {
        return currentBytes > 0 && currentBytes + incomingBytes > MAX_BYTES;
    }

    /** Keep lines dated within retention; undated lines are kept, as on Windows. */
    static List<String> withinRetention(List<String> lines, LocalDate today) {
        List<String> kept = new ArrayList<>();
        LocalDate cutoff = today.minusDays(RETENTION_DAYS);
        for (String line : lines) {
            LocalDate day = null;
            if (line != null && line.length() >= 10) {
                try { day = LocalDate.parse(line.substring(0, 10)); }
                catch (RuntimeException ignored) { }
            }
            if (day != null && day.isBefore(cutoff)) continue;
            kept.add(line);
        }
        return kept;
    }

    static void append(Context context, String message) {
        if (context == null) return;
        synchronized (GATE) {
            try {
                File file = new File(context.getFilesDir(), NAME);
                // Enforce retention once a day, across every file, so a quiet
                // device that never reaches the size cap still drops old lines.
                LocalDate today = LocalDate.now();
                if (!today.equals(lastTrimDay)) { lastTrimDay = today; trimExpired(file, today); }
                String line = format(LocalDateTime.now(), message) + "\n";
                if (file.exists() && shouldRotate(file.length(),
                        line.getBytes(StandardCharsets.UTF_8).length))
                    rotate(file);
                try (BufferedWriter writer = new BufferedWriter(new OutputStreamWriter(
                        new FileOutputStream(file, true), StandardCharsets.UTF_8))) {
                    writer.write(line);
                }
            } catch (IOException | RuntimeException ignored) {
                // Logging must never break the timer.
            }
        }
    }

    /** Drops lines older than retention from every file; empty rotated files are deleted. */
    static void trimExpired(File file, LocalDate today) {
        for (int index = 0; index <= ROTATED_FILES; index++) {
            File part = index == 0 ? file : rotated(file, index);
            try {
                if (!part.exists()) continue;
                List<String> lines = readLines(part);
                List<String> kept = withinRetention(lines, today);
                if (kept.size() == lines.size()) continue;
                if (kept.isEmpty() && index > 0) { part.delete(); continue; }
                try (BufferedWriter writer = new BufferedWriter(new OutputStreamWriter(
                        new FileOutputStream(part, false), StandardCharsets.UTF_8))) {
                    for (String line : kept) { writer.write(line); writer.write('\n'); }
                }
            } catch (IOException | RuntimeException ignored) { }
        }
    }

    /**
     * The newest part of the log, cut at a line start, so the viewer stays
     * quick and Copy stays under Android's clipboard size limit.
     */
    static String recent(String text, int maxChars) {
        if (text.length() <= maxChars) return text;
        int start = text.length() - maxChars;
        int lineStart = text.indexOf('\n', start);
        return lineStart < 0 ? text.substring(start) : text.substring(lineStart + 1);
    }

    private static void rotate(File file) {
        try {
            List<String> kept = withinRetention(readLines(file), LocalDate.now());
            try (BufferedWriter writer = new BufferedWriter(new OutputStreamWriter(
                    new FileOutputStream(file, false), StandardCharsets.UTF_8))) {
                for (String line : kept) { writer.write(line); writer.write('\n'); }
            }
        } catch (IOException ignored) { }
        for (int index = ROTATED_FILES; index >= 1; index--) {
            File from = index == 1 ? file : rotated(file, index - 1);
            File to = rotated(file, index);
            if (to.exists()) to.delete();
            if (from.exists()) from.renameTo(to);
        }
    }

    private static File rotated(File file, int index) {
        return new File(file.getParentFile(), NAME + "." + index);
    }

    private static List<String> readLines(File file) throws IOException {
        List<String> lines = new ArrayList<>();
        try (BufferedReader reader = new BufferedReader(new InputStreamReader(
                new FileInputStream(file), StandardCharsets.UTF_8))) {
            String line;
            while ((line = reader.readLine()) != null) lines.add(line);
        }
        return lines;
    }

    /** Oldest first, current file last: one chronological text for the viewer. */
    static String readAll(Context context) {
        synchronized (GATE) {
            StringBuilder text = new StringBuilder();
            File file = new File(context.getFilesDir(), NAME);
            for (int index = ROTATED_FILES; index >= 0; index--) {
                File part = index == 0 ? file : rotated(file, index);
                try {
                    if (!part.exists()) continue;
                    for (String line : readLines(part)) text.append(line).append('\n');
                } catch (IOException | RuntimeException ignored) { }
            }
            return text.toString();
        }
    }

    /** Changes whenever the log does, without reading it. */
    static String stamp(Context context) {
        synchronized (GATE) {
            File file = new File(context.getFilesDir(), NAME);
            return file.length() + ":" + file.lastModified();
        }
    }

    static void clear(Context context) {
        synchronized (GATE) {
            File file = new File(context.getFilesDir(), NAME);
            for (int index = 0; index <= ROTATED_FILES; index++) {
                File part = index == 0 ? file : rotated(file, index);
                if (part.exists()) part.delete();
            }
        }
    }
}
