package com.unity3d.player;

import android.app.ActivityManager;
import android.content.Intent;
import android.os.Bundle;
import android.util.Log;
import android.view.ViewGroup;

// The PICO bridge looks up this exact class and getInstance() signature.
public class SpatialAdapterPlayerActivity extends UnityPlayerActivity {
    private static SpatialAdapterPlayerActivity instance;
    public static SpatialAdapterPlayerActivity getInstance() { return instance; }

    @Override protected void onCreate(Bundle state) {
        super.onCreate(state);
        instance = this;
        int layout = getResources().getIdentifier("ob_sketchbook", "layout", getPackageName());
        android.view.View book = getLayoutInflater().inflate(layout, null);
        addContentView(book, new ViewGroup.LayoutParams(-1, -1));
        android.view.View card = book.findViewWithTag("Wire");
        card.setOnClickListener(view -> {
            Log.i("OBBook", "open Wire");
            startActivity(new Intent(this, SecondVolumeActivity.class)
                    .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK));
        });
        card.post(() -> {
            int[] xy = new int[2];
            card.getLocationOnScreen(xy);
            Log.i("OBBook", "display=" + card.getDisplay().getDisplayId()
                    + " card=" + (xy[0] + card.getWidth()/2) + "," + (xy[1] + card.getHeight()/2));
        });
    }

    @Override protected void onResume() {
        super.onResume();
        super.onWindowFocusChanged(true);
    }

    @Override protected void onPause() {
        super.onPause();
        super.onWindowFocusChanged(false);
    }

    @Override public void onWindowFocusChanged(boolean focus) {
        // Match the adapter's synthetic focus while other spatial windows are active.
    }

    @Override protected void onDestroy() {
        if (isFinishing()) {
            for (ActivityManager.AppTask task : getSystemService(ActivityManager.class).getAppTasks()) {
                ActivityManager.RecentTaskInfo info = task.getTaskInfo();
                if (info.baseActivity != null &&
                        SecondVolumeActivity.class.getName().equals(info.baseActivity.getClassName())) {
                    Log.i("OBBook", "closing artwork task=" + info.taskId);
                    task.finishAndRemoveTask();
                }
            }
        }
        instance = null;
        super.onDestroy();
    }
}