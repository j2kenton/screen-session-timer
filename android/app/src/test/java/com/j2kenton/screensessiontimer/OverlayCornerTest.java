package com.j2kenton.screensessiontimer;

import org.junit.Test;

import static com.j2kenton.screensessiontimer.OverlayCorner.*;
import static org.junit.Assert.assertEquals;

public final class OverlayCornerTest {
    @Test public void swipesFollowTheDominantDirection() {
        assertEquals(TOP_LEFT, TOP_RIGHT.swipe(-90, 10, false));
        assertEquals(BOTTOM_LEFT, TOP_LEFT.swipe(10, 90, false));
        assertEquals(BOTTOM_RIGHT, BOTTOM_LEFT.swipe(90, -10, false));
        assertEquals(TOP_RIGHT, BOTTOM_RIGHT.swipe(-10, -90, false));
    }

    @Test public void labelsNameEachCornerForAccessibilityActions() {
        assertEquals("top left", TOP_LEFT.label());
        assertEquals("top right", TOP_RIGHT.label());
        assertEquals("bottom left", BOTTOM_LEFT.label());
        assertEquals("bottom right", BOTTOM_RIGHT.label());
    }

    @Test public void diagonalAndCenterDragsChangeBothEdges() {
        assertEquals(BOTTOM_LEFT, TOP_RIGHT.swipe(-90, 80, false));
        assertEquals(TOP_RIGHT, BOTTOM_LEFT.swipe(90, -80, false));
        assertEquals(BOTTOM_LEFT, TOP_RIGHT.swipe(-160, 450, true));
        assertEquals(TOP_RIGHT, TOP_RIGHT.swipe(90, -5, false));
    }
}
