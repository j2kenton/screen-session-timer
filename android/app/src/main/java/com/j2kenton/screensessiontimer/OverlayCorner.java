package com.j2kenton.screensessiontimer;

enum OverlayCorner {
    TOP_LEFT(false, false), TOP_RIGHT(true, false), BOTTOM_LEFT(false, true), BOTTOM_RIGHT(true, true);

    final boolean right;
    final boolean bottom;

    OverlayCorner(boolean right, boolean bottom) {
        this.right = right;
        this.bottom = bottom;
    }

    String label() {
        return (bottom ? "bottom " : "top ") + (right ? "right" : "left");
    }

    OverlayCorner swipe(float dx, float dy, boolean releasedInCenter) {
        if (releasedInCenter) return at(!right, !bottom);
        float horizontal = Math.abs(dx);
        float vertical = Math.abs(dy);
        return at(horizontal * 2 >= vertical && horizontal > 0 ? dx > 0 : right,
                vertical * 2 >= horizontal && vertical > 0 ? dy > 0 : bottom);
    }

    private static OverlayCorner at(boolean right, boolean bottom) {
        if (bottom) return right ? BOTTOM_RIGHT : BOTTOM_LEFT;
        return right ? TOP_RIGHT : TOP_LEFT;
    }
}
