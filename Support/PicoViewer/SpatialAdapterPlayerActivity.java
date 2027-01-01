package com.unity3d.player;

import android.content.Intent;
import android.os.Bundle;
import android.util.Log;

// The adapter locates the foreground activity by this class and getter.
public class SpatialAdapterPlayerActivity extends UnityPlayerGameActivity {
    private static volatile SpatialAdapterPlayerActivity instance;
    public static SpatialAdapterPlayerActivity getInstance() { return instance; }

    @Override protected void onCreate(Bundle state) {
        super.onCreate(state);
        instance = this;
        Log.i("OBVolume", "Open Brush browser ready");
    }

    private static native int submitOnPlayerThread(long request);

    public static void prepareViewer() {
        if (instance == null) throw new IllegalStateException("Missing Open Brush activity");
        System.loadLibrary("spatial_pack_loader");
        System.loadLibrary("spatialadapter_backend");
        System.loadLibrary("obribbon");
    }

    public static void openViewer() {
        SpatialAdapterPlayerActivity host = instance;
        host.runOnUiThread(() -> {
            Log.i("OBVolume", "opening sketch");
            host.startActivity(new Intent(host, SecondVolumeActivity.class)
                .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK));
        });
    }

    // Local test builds only. PixelCopy reads just our planar window.
    @Override protected void onNewIntent(Intent intent) {
        super.onNewIntent(intent);
        if (intent.getBooleanExtra("obCaptureBrowser", false)) {
            getWindow().getDecorView().postDelayed(this::captureBrowser, 400);
        }
    }

    private android.view.SurfaceView findSurface(android.view.View view) {
        if (view instanceof android.view.SurfaceView) return (android.view.SurfaceView)view;
        if (view instanceof android.view.ViewGroup) {
            android.view.ViewGroup group = (android.view.ViewGroup)view;
            for (int i = 0; i < group.getChildCount(); ++i) {
                android.view.SurfaceView surface = findSurface(group.getChildAt(i));
                if (surface != null) return surface;
            }
        }
        return null;
    }

    private void captureBrowser() {
        android.view.SurfaceView view = findSurface(getWindow().getDecorView());
        if (view == null || !view.getHolder().getSurface().isValid()) return;
        if (view.getWidth() < 1 || view.getHeight() < 1) return;
        android.graphics.Bitmap frame = android.graphics.Bitmap.createBitmap(
            view.getWidth(), view.getHeight(), android.graphics.Bitmap.Config.ARGB_8888);
        android.view.PixelCopy.request(view, frame, result -> {
            try {
                if (result != android.view.PixelCopy.SUCCESS) {
                    Log.w("OBVolume", "PixelCopy failed " + result);
                    return;
                }
                try (java.io.FileOutputStream file = new java.io.FileOutputStream(
                        new java.io.File(getExternalFilesDir(null), "ob-browser.jpg"))) {
                    frame.compress(android.graphics.Bitmap.CompressFormat.JPEG, 90, file);
                    Log.i("OBVolume", "browser " + frame.getWidth() + "x" + frame.getHeight());
                }
            } catch (java.io.IOException e) {
                Log.e("OBVolume", "browser capture failed", e);
            } finally {
                frame.recycle();
            }
        }, new android.os.Handler(getMainLooper()));
    }

    @Override public boolean dispatchTouchEvent(android.view.MotionEvent event) {
        if (event.getActionMasked() == android.view.MotionEvent.ACTION_DOWN) {
            Log.i("OBVolume", "touch " + event.getX() + "," + event.getY());
        }
        return super.dispatchTouchEvent(event);
    }

    @Override protected void onDestroy() {
        if (instance == this) instance = null;
        super.onDestroy();
    }
}
