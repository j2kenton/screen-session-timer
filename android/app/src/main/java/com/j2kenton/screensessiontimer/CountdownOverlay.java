package com.j2kenton.screensessiontimer;

import android.animation.Animator;
import android.animation.AnimatorListenerAdapter;
import android.animation.ValueAnimator;
import android.content.Context;
import android.content.Intent;
import android.graphics.Color;
import android.graphics.PixelFormat;
import android.graphics.Rect;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;
import android.os.Bundle;
import android.os.SystemClock;
import android.text.SpannableString;
import android.text.Spanned;
import android.text.style.RelativeSizeSpan;
import android.util.Log;
import android.view.Gravity;
import android.view.MotionEvent;
import android.view.SoundEffectConstants;
import android.view.View;
import android.view.ViewConfiguration;
import android.view.accessibility.AccessibilityNodeInfo;
import android.view.WindowManager;
import android.widget.TextView;

final class CountdownOverlay {
    private final Context context;
    private final WindowManager windows;
    private final TimerPreferences preferences;
    private final int margin;
    private final int touchSlop;
    private final int swipeThreshold;
    private final OverlaySnooze snooze = new OverlaySnooze();
    private OverlayCorner corner;
    private TextView label;
    private GradientDrawable background;
    private WindowManager.LayoutParams params;
    private ValueAnimator movement;
    private float downX;
    private float downY;
    private boolean swiping;
    private boolean ignoreTouch;
    private int attachFailures;
    private long nextAttachAt;
    private boolean finalWarning;
    // Custom accessibility action ids, generated once per process.
    private static final int ACTION_HIDE = View.generateViewId();
    private static final int[] ACTION_MOVE = {
            View.generateViewId(), View.generateViewId(), View.generateViewId(), View.generateViewId()};

    CountdownOverlay(Context context, TimerPreferences preferences) {
        this.context = context;
        this.preferences = preferences;
        windows = context.getSystemService(WindowManager.class);
        corner = preferences.overlayCorner();
        margin = dp(10);
        touchSlop = ViewConfiguration.get(context).getScaledTouchSlop();
        swipeThreshold = Math.max(touchSlop, dp(14));
    }

    /** The hint, when there is one, goes in smaller text under the countdown. */
    void show(String countdown, String hint, boolean overdue, boolean newWarning, boolean finalWarning) {
        this.finalWarning = finalWarning;
        if (newWarning || finalWarning) restore();
        if (isSnoozed(SystemClock.elapsedRealtime())) return;
        if (label == null && SystemClock.elapsedRealtime() < nextAttachAt) return;
        if (label == null && !attach()) return;
        String text = hint.isEmpty() ? countdown : countdown + "\n" + hint;
        if (!text.contentEquals(label.getText())) {
            SpannableString styled = new SpannableString(text);
            if (!hint.isEmpty()) styled.setSpan(new RelativeSizeSpan(0.85f), countdown.length(), text.length(),
                    Spanned.SPAN_EXCLUSIVE_EXCLUSIVE);
            label.setText(styled);
            label.setContentDescription((hint.isEmpty() ? countdown : countdown + ". " + hint.replaceAll("\\.$", ""))
                    + ". Tap for parent controls. Accessibility actions can move or hide it.");
        }
        background.setColor(overdue ? Color.rgb(100, 52, 25) : Color.rgb(19, 52, 50));
    }

    boolean isSnoozed(long now) {
        return snooze.isHidden(now);
    }

    void restore() {
        snooze.restore();
    }

    private boolean attach() {
        TextView view = new TextView(context);
        view.setTextSize(16);
        view.setMaxWidth(dp(260));
        view.setTextColor(Color.WHITE);
        view.setTypeface(Typeface.DEFAULT, Typeface.BOLD);
        view.setPadding(dp(12), dp(7), dp(12), dp(7));
        view.setOnClickListener(clicked -> context.startActivity(new Intent(context, MainActivity.OverlayControls.class)
                .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK | Intent.FLAG_ACTIVITY_SINGLE_TOP)));
        view.setOnTouchListener(this::handleTouch);
        view.setImportantForAccessibility(View.IMPORTANT_FOR_ACCESSIBILITY_YES);
        view.setAccessibilityDelegate(new View.AccessibilityDelegate() {
            @Override public void onInitializeAccessibilityNodeInfo(View host, AccessibilityNodeInfo info) {
                super.onInitializeAccessibilityNodeInfo(host, info);
                // TalkBack alternative to swiping: move to any other corner, or
                // hide for five minutes (not during the final warning, matching
                // the swipe rule).
                for (OverlayCorner destination : OverlayCorner.values()) {
                    if (destination == corner) continue;
                    info.addAction(new AccessibilityNodeInfo.AccessibilityAction(
                            ACTION_MOVE[destination.ordinal()],
                            "Move countdown to " + destination.label()));
                }
                if (!finalWarning) {
                    info.addAction(new AccessibilityNodeInfo.AccessibilityAction(
                            ACTION_HIDE, "Hide countdown for 5 minutes"));
                }
            }

            @Override public boolean performAccessibilityAction(View host, int action, Bundle arguments) {
                if (action == ACTION_HIDE) {
                    if (finalWarning) return false;
                    hideForFiveMinutes(host);
                    return true;
                }
                for (OverlayCorner destination : OverlayCorner.values()) {
                    if (action == ACTION_MOVE[destination.ordinal()]) {
                        if (destination == corner || movement != null || label == null) return false;
                        Rect frame = new Rect();
                        host.getWindowVisibleDisplayFrame(frame);
                        move(destination, frame);
                        host.announceForAccessibility("Countdown moved to " + destination.label());
                        return true;
                    }
                }
                return super.performAccessibilityAction(host, action, arguments);
            }
        });
        background = new GradientDrawable();
        background.setCornerRadius(dp(12));
        view.setBackground(background);
        params = new WindowManager.LayoutParams(
                WindowManager.LayoutParams.WRAP_CONTENT, WindowManager.LayoutParams.WRAP_CONTENT,
                WindowManager.LayoutParams.TYPE_ACCESSIBILITY_OVERLAY,
                WindowManager.LayoutParams.FLAG_NOT_FOCUSABLE,
                PixelFormat.TRANSLUCENT);
        anchor();
        params.setTitle("Screen Session Timer countdown");
        try {
            windows.addView(view, params);
            label = view;
            attachFailures = 0;
            nextAttachAt = 0;
            return true;
        } catch (WindowManager.BadTokenException | WindowManager.InvalidDisplayException unavailable) {
            // Retry with backoff instead of latching off for the whole turn:
            // the token/display often recovers within seconds.
            attachFailures++;
            nextAttachAt = SystemClock.elapsedRealtime() + OverlayRetry.attachDelayMs(attachFailures);
            Log.w("ScreenSessionTimer", "Countdown overlay is unavailable; will retry", unavailable);
            return false;
        }
    }

    private boolean handleTouch(View view, MotionEvent event) {
        float dx = event.getRawX() - downX;
        float dy = event.getRawY() - downY;
        float distance = Math.max(Math.abs(dx), Math.abs(dy));
        switch (event.getActionMasked()) {
            case MotionEvent.ACTION_DOWN:
                downX = event.getRawX();
                downY = event.getRawY();
                swiping = false;
                ignoreTouch = movement != null;
                break;
            case MotionEvent.ACTION_MOVE:
                swiping |= distance > touchSlop;
                break;
            case MotionEvent.ACTION_UP:
                if (ignoreTouch) break;
                if (distance >= swipeThreshold) {
                    Rect frame = new Rect();
                    view.getWindowVisibleDisplayFrame(frame);
                    float insetX = frame.width() / 3f;
                    float insetY = frame.height() / 3f;
                    boolean center = event.getRawX() > frame.left + insetX && event.getRawX() < frame.right - insetX
                            && event.getRawY() > frame.top + insetY && event.getRawY() < frame.bottom - insetY;
                    OverlayCorner destination = corner.swipe(dx, dy, center);
                    if (destination != corner) move(destination, frame);
                    else if (!finalWarning) hideForFiveMinutes(view);
                } else if (!swiping && distance <= touchSlop
                        && event.getEventTime() - event.getDownTime() <= ViewConfiguration.getLongPressTimeout()) {
                    view.performClick();
                }
                break;
            case MotionEvent.ACTION_POINTER_DOWN:
            case MotionEvent.ACTION_CANCEL:
                ignoreTouch = true;
                break;
            default: break;
        }
        return true;
    }

    /** From the Alerts window. The final warning stays on screen, as with a swipe. */
    void hideForFiveMinutes() {
        if (label != null && finalWarning) return;
        snooze.start(SystemClock.elapsedRealtime());
        hide();
    }

    private void hideForFiveMinutes(View view) {
        if (preferences.alertSounds().clickOnHide()) view.playSoundEffect(SoundEffectConstants.CLICK);
        snooze.start(SystemClock.elapsedRealtime());
        hide();
    }

    private void move(OverlayCorner destination, Rect frame) {
        if (label != null && preferences.alertSounds().clickOnMove(preferences.moveSound()))
            label.playSoundEffect(SoundEffectConstants.CLICK);
        int horizontal = corner.right == destination.right ? 0 : Math.max(0, frame.width() - label.getWidth() - 2 * margin);
        int vertical = corner.bottom == destination.bottom ? 0 : Math.max(0, frame.height() - label.getHeight() - 2 * margin);
        corner = destination;
        preferences.setOverlayCorner(corner);
        movement = ValueAnimator.ofFloat(0, 1);
        movement.setDuration(180);
        movement.addUpdateListener(animation -> {
            float progress = (float)animation.getAnimatedValue();
            params.x = margin + Math.round(horizontal * progress);
            params.y = margin + Math.round(vertical * progress);
            updateLayout();
        });
        movement.addListener(new AnimatorListenerAdapter() {
            @Override public void onAnimationEnd(Animator animation) {
                if (movement != animation) return;
                movement = null;
                anchor();
                updateLayout();
            }
        });
        movement.start();
    }

    private void anchor() {
        params.gravity = (corner.bottom ? Gravity.BOTTOM : Gravity.TOP) | (corner.right ? Gravity.RIGHT : Gravity.LEFT);
        params.x = margin;
        params.y = margin;
    }

    private void updateLayout() {
        if (label == null) return;
        try { windows.updateViewLayout(label, params); }
        catch (IllegalArgumentException | WindowManager.BadTokenException gone) { label = null; }
    }

    void hide() {
        if (movement != null) {
            ValueAnimator animation = movement;
            movement = null;
            animation.cancel();
        }
        if (label != null) {
            try { windows.removeViewImmediate(label); }
            catch (IllegalArgumentException | WindowManager.BadTokenException gone) { }
            label = null;
        }
        attachFailures = 0;
        nextAttachAt = 0;
    }

    private int dp(int value) {
        return Math.round(value * context.getResources().getDisplayMetrics().density);
    }
}
