package com.j2kenton.screensessiontimer;

import android.content.Context;
import android.graphics.Color;
import android.graphics.PixelFormat;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;
import android.util.Log;
import android.view.Gravity;
import android.view.View;
import android.view.WindowManager;
import android.widget.TextView;

final class CountdownOverlay {
    private final Context context;
    private final WindowManager windows;
    private TextView label;
    private GradientDrawable background;
    private boolean attachFailed;

    CountdownOverlay(Context context) {
        this.context = context;
        windows = context.getSystemService(WindowManager.class);
    }

    void show(String text, boolean overdue) {
        if (attachFailed) return;
        if (label == null && !attach()) return;
        if (!text.contentEquals(label.getText())) label.setText(text);
        background.setColor(overdue ? Color.rgb(100, 52, 25) : Color.rgb(19, 52, 50));
    }

    private boolean attach() {
        TextView view = new TextView(context);
        view.setTextSize(16);
        view.setTextColor(Color.WHITE);
        view.setTypeface(Typeface.DEFAULT, Typeface.BOLD);
        view.setPadding(dp(12), dp(7), dp(12), dp(7));
        view.setImportantForAccessibility(View.IMPORTANT_FOR_ACCESSIBILITY_NO);
        background = new GradientDrawable();
        background.setCornerRadius(dp(12));
        view.setBackground(background);
        WindowManager.LayoutParams params = new WindowManager.LayoutParams(
                WindowManager.LayoutParams.WRAP_CONTENT, WindowManager.LayoutParams.WRAP_CONTENT,
                WindowManager.LayoutParams.TYPE_ACCESSIBILITY_OVERLAY,
                WindowManager.LayoutParams.FLAG_NOT_FOCUSABLE | WindowManager.LayoutParams.FLAG_NOT_TOUCHABLE,
                PixelFormat.TRANSLUCENT);
        params.gravity = Gravity.TOP | Gravity.END;
        params.x = dp(10);
        params.y = dp(10);
        params.setTitle("Screen Session Timer countdown");
        try {
            windows.addView(view, params);
            label = view;
            return true;
        } catch (WindowManager.BadTokenException | WindowManager.InvalidDisplayException unavailable) {
            attachFailed = true;
            Log.w("ScreenSessionTimer", "Countdown overlay is unavailable", unavailable);
            return false;
        }
    }

    void hide() {
        if (label != null) {
            windows.removeViewImmediate(label);
            label = null;
        }
        attachFailed = false;
    }

    private int dp(int value) {
        return Math.round(value * context.getResources().getDisplayMetrics().density);
    }
}
