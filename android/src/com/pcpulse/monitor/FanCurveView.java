package com.pcpulse.monitor;

import android.content.Context;
import android.graphics.Canvas;
import android.graphics.Paint;
import android.graphics.Path;
import android.view.MotionEvent;
import android.view.View;

import org.json.JSONArray;
import org.json.JSONObject;

/**
 * Touch editor for a 10-point fan curve. Applies the same limits the agent validates:
 * rising temperatures, non-decreasing duty, at least 70% from 85 °C, last point fixed at 100 °C / 100%.
 */
final class FanCurveView extends View {
    private static final int MIN_TEMP = 25;
    private static final int MAX_TEMP = 100;
    private final int[] temps;
    private final int[] duties;
    private final Paint line = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Paint dot = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Paint grid = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Paint text = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final float density;
    private int dragging = -1;

    FanCurveView(Context context, JSONArray curve, int accent, int muted, int field) {
        super(context);
        density = context.getResources().getDisplayMetrics().density;
        int count = curve == null ? 0 : curve.length();
        temps = new int[count];
        duties = new int[count];
        for (int i = 0; i < count; i++) {
            JSONObject point = curve.optJSONObject(i);
            temps[i] = point == null ? 0 : point.optInt("temperature");
            duties[i] = point == null ? 0 : point.optInt("duty");
        }
        line.setColor(accent);
        line.setStrokeWidth(3 * density);
        line.setStyle(Paint.Style.STROKE);
        dot.setColor(accent);
        grid.setColor(muted);
        grid.setAlpha(60);
        grid.setStrokeWidth(density);
        text.setColor(muted);
        text.setTextSize(11 * density);
        setBackgroundColor(field);
        setContentDescription("Крива вентилятора. Перетягуйте точки.");
    }

    JSONArray toJson() throws Exception {
        JSONArray result = new JSONArray();
        for (int i = 0; i < temps.length; i++) {
            result.put(new JSONObject().put("temperature", temps[i]).put("duty", duties[i]));
        }
        return result;
    }

    @Override
    protected void onMeasure(int widthSpec, int heightSpec) {
        setMeasuredDimension(MeasureSpec.getSize(widthSpec), (int) (200 * density));
    }

    private float x(int temp) {
        return pad() + (temp - MIN_TEMP) / (float) (MAX_TEMP - MIN_TEMP) * (getWidth() - 2 * pad());
    }

    private float y(int duty) {
        return pad() + (100 - duty) / 100f * (getHeight() - 3 * pad());
    }

    private float pad() {
        return 14 * density;
    }

    @Override
    protected void onDraw(Canvas canvas) {
        for (int duty = 0; duty <= 100; duty += 25) {
            canvas.drawLine(pad(), y(duty), getWidth() - pad(), y(duty), grid);
        }
        if (temps.length == 0) {
            return;
        }
        Path path = new Path();
        for (int i = 0; i < temps.length; i++) {
            if (i == 0) path.moveTo(x(temps[i]), y(duties[i]));
            else path.lineTo(x(temps[i]), y(duties[i]));
        }
        canvas.drawPath(path, line);
        for (int i = 0; i < temps.length; i++) {
            canvas.drawCircle(x(temps[i]), y(duties[i]), (i == dragging ? 9 : 6) * density, dot);
        }
        String caption = dragging >= 0 ? temps[dragging] + " °C → " + duties[dragging] + "%"
                : "Від 85 °C мінімум 70%. Остання точка 100 °C / 100%.";
        canvas.drawText(caption, pad(), getHeight() - pad() * 0.6f, text);
    }

    @Override
    public boolean onTouchEvent(MotionEvent event) {
        switch (event.getActionMasked()) {
            case MotionEvent.ACTION_DOWN:
                dragging = nearest(event.getX(), event.getY());
                if (dragging >= 0) {
                    getParent().requestDisallowInterceptTouchEvent(true);
                    invalidate();
                    return true;
                }
                return false;
            case MotionEvent.ACTION_MOVE:
                if (dragging >= 0) {
                    move(dragging, event.getX(), event.getY());
                    invalidate();
                }
                return true;
            case MotionEvent.ACTION_UP:
            case MotionEvent.ACTION_CANCEL:
                dragging = -1;
                getParent().requestDisallowInterceptTouchEvent(false);
                invalidate();
                return true;
            default:
                return super.onTouchEvent(event);
        }
    }

    private int nearest(float px, float py) {
        int best = -1;
        float limit = 28 * density;
        for (int i = 0; i < temps.length - 1; i++) {
            float distance = (float) Math.hypot(px - x(temps[i]), py - y(duties[i]));
            if (distance < limit) {
                limit = distance;
                best = i;
            }
        }
        return best;
    }

    private void move(int i, float px, float py) {
        int temp = Math.round(MIN_TEMP + (px - pad()) / (getWidth() - 2 * pad()) * (MAX_TEMP - MIN_TEMP));
        int duty = Math.round(100 - (py - pad()) / (getHeight() - 3 * pad()) * 100);
        int low = i == 0 ? MIN_TEMP : temps[i - 1] + 1;
        int high = Math.max(low, temps[i + 1] - 1);
        temp = Math.max(low, Math.min(high, temp));
        int minDuty = i == 0 ? 0 : duties[i - 1];
        if (temp >= 85) {
            minDuty = Math.max(minDuty, 70);
        }
        int maxDuty = Math.max(minDuty, duties[i + 1]);
        duty = Math.max(minDuty, Math.min(maxDuty, duty));
        temps[i] = temp;
        duties[i] = duty;
    }
}
