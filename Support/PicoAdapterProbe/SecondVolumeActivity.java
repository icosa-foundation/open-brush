package com.unity3d.player;

import android.app.Activity;
import android.os.Bundle;
import android.os.Handler;
import android.util.Log;

public class SecondVolumeActivity extends Activity {
    private native boolean bindVolume();
    private native void unbindVolume();
    private final Handler handler = new Handler(android.os.Looper.getMainLooper());
    private volatile boolean bound;
    private volatile boolean closed;
    private int attempts;

    @Override protected void onCreate(Bundle state) {
        super.onCreate(state);
        Log.i("OBVolumes", "second window created");
        getWindow().getDecorView().setBackgroundColor(0);
        System.loadLibrary("obribbon");
        handler.post(this::attach);
    }

    private void attach() {
        SpatialAdapterPlayerActivity host = SpatialAdapterPlayerActivity.getInstance();
        if (closed || host == null || ++attempts > 100) {
            Log.e("OBVolumes", "Open viewer A first");
            finish();
            return;
        }
        host.mUnityPlayer.invokeOnMainThread(() -> {
            if (closed) return;
            bound = bindVolume();
            if (!bound) handler.postDelayed(this::attach, 100);
        });
    }

    @Override protected void onDestroy() {
        handler.removeCallbacksAndMessages(null);
        closed = true;
        SpatialAdapterPlayerActivity host = SpatialAdapterPlayerActivity.getInstance();
        if (host != null) host.mUnityPlayer.invokeOnMainThread(() -> {
            if (bound) unbindVolume();
        });
        super.onDestroy();
    }
}