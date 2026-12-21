// Copyright 2026 The Open Brush Authors. Licensed under the Apache License, Version 2.0.
package foundation.icosa.openbrush;

import android.app.Activity;
import android.app.Fragment;
import android.content.Context;
import android.content.Intent;
import android.content.UriPermission;
import android.database.Cursor;
import android.net.Uri;
import android.media.MediaScannerConnection;
import android.os.Bundle;
import android.os.Environment;
import android.provider.DocumentsContract;
import android.provider.MediaStore;
import com.unity3d.player.UnityPlayer;
import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.ByteArrayOutputStream;
import java.util.ArrayDeque;
import java.util.ArrayList;
import java.util.HashSet;
import java.util.Locale;
import java.util.UUID;
import java.util.concurrent.CountDownLatch;
import java.util.concurrent.TimeUnit;
import org.json.JSONArray;
import org.json.JSONObject;

public final class DirectStorage {
    private static final String AUTHORITY = "com.android.externalstorage.documents";

    // Keep the read buffer in Java: JNI does not copy writes back into C# byte arrays.
    public static byte[] readAsset(String path) throws IOException {
        if (UnityPlayer.currentActivity == null) throw new IOException("Activity is unavailable");
        try (InputStream input = UnityPlayer.currentActivity.getAssets().open(path);
             ByteArrayOutputStream output = new ByteArrayOutputStream()) {
            byte[] buffer = new byte[64 * 1024];
            int count;
            while ((count = input.read(buffer)) != -1) output.write(buffer, 0, count);
            return output.toByteArray();
        }
    }

    // Packed pose clips need random access, which compressed APK entries cannot provide.
    public static String cacheRigAsset(String build, String name) throws IOException {
        if (UnityPlayer.currentActivity == null) throw new IOException("Activity is unavailable");
        if (!validName(build) || !validName(name)) throw new IOException("Invalid Rig Lab asset");
        File dir = new File(UnityPlayer.currentActivity.getCacheDir(), "RigLab/" + build);
        if (!dir.isDirectory() && !dir.mkdirs()) throw new IOException("Cannot create Rig Lab cache");
        File file = new File(dir, name);
        if (!file.isFile()) {
            File temp = File.createTempFile("rig", ".tmp", dir);
            try {
                try (InputStream input = UnityPlayer.currentActivity.getAssets().open("RigLab/" + name);
                     FileOutputStream output = new FileOutputStream(temp)) {
                    byte[] buffer = new byte[64 * 1024];
                    int count;
                    while ((count = input.read(buffer)) != -1) output.write(buffer, 0, count);
                }
                if (!temp.renameTo(file)) throw new IOException("Cannot cache " + name);
            } finally {
                temp.delete();
            }
        }
        return file.getAbsolutePath();
    }

    public static String documentsRoot(String name) throws IOException {
        if (!validName(name)) throw new IOException("Invalid workspace folder name");
        return new File(Environment.getExternalStoragePublicDirectory(Environment.DIRECTORY_DOCUMENTS),
            name).getCanonicalPath();
    }

    private static boolean validName(String name) {
        return name != null && !name.isEmpty() && !name.equals(".") && !name.equals("..")
            && name.indexOf('/') < 0 && name.indexOf('\\') < 0 && name.indexOf('\0') < 0;
    }

    private static String rootId(String name) throws IOException {
        String base = Environment.getExternalStorageDirectory().getCanonicalPath() + "/";
        String root = documentsRoot(name);
        if (!root.startsWith(base)) throw new IOException("Workspace is not on primary shared storage");
        return "primary:" + root.substring(base.length());
    }

    private static boolean matches(Uri tree, String name) throws IOException {
        return AUTHORITY.equals(tree.getAuthority()) && DocumentsContract.isTreeUri(tree)
            && rootId(name).equals(DocumentsContract.getTreeDocumentId(tree));
    }

    public static void begin(String name, String receiver) {
        Activity activity = UnityPlayer.currentActivity;
        if (activity == null) { send(receiver, "OnStorageError", "Android activity is unavailable"); return; }
        try {
            File root = new File(documentsRoot(name));
            if (!root.isDirectory() && !root.mkdirs()) throw new IOException("Cannot create Documents workspace");
            for (UriPermission grant : activity.getContentResolver().getPersistedUriPermissions()) {
                if (grant.isReadPermission() && grant.isWritePermission() && matches(grant.getUri(), name)) {
                    prepare(activity.getApplicationContext(), grant.getUri(), name, receiver, false);
                    return;
                }
            }
            send(receiver, "OnStoragePickerRequired", "");
        } catch (Exception error) { send(receiver, "OnStorageError", error.toString()); }
    }

    private static void launchPicker(Activity activity, String name, String receiver) {
        try {
            Picker picker = new Picker();
            Bundle args = new Bundle();
            args.putString("name", name);
            args.putString("receiver", receiver);
            picker.setArguments(args);
            activity.getFragmentManager().beginTransaction().add(picker, "OBDS_Picker").commit();
            activity.getFragmentManager().executePendingTransactions();
            picker.launch();
        } catch (Exception error) { send(receiver, "OnStorageError", error.toString()); }
    }

    // Called only after Unity has dismissed its explanation and stopped startup XR.
    public static void chooseFolder(String name, String receiver) {
        Activity activity = UnityPlayer.currentActivity;
        if (activity == null) { send(receiver, "OnStorageError", "Android activity is unavailable"); return; }
        activity.runOnUiThread(() -> {
            try {
                if (activity.isFinishing() || activity.isDestroyed()) {
                    send(receiver, "OnStorageCanceled", "");
                    return;
                }
                launchPicker(activity, name, receiver);
            } catch (Exception error) { send(receiver, "OnStorageError", error.toString()); }
        });
    }

    public static final class Picker extends Fragment {
        public void launch() {
            try {
                Intent intent = new Intent(Intent.ACTION_OPEN_DOCUMENT_TREE);
                intent.addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION | Intent.FLAG_GRANT_WRITE_URI_PERMISSION
                    | Intent.FLAG_GRANT_PERSISTABLE_URI_PERMISSION);
                intent.putExtra(DocumentsContract.EXTRA_INITIAL_URI,
                    DocumentsContract.buildDocumentUri(AUTHORITY, rootId(getArguments().getString("name"))));
                startActivityForResult(intent, 7420);
            } catch (Exception error) {
                send(getArguments().getString("receiver"), "OnStorageError", error.toString());
                remove();
            }
        }

        @Override public void onActivityResult(int request, int result, Intent data) {
            if (request != 7420) return;
            String receiver = getArguments().getString("receiver");
            String name = getArguments().getString("name");
            try {
                if (result != Activity.RESULT_OK || data == null || data.getData() == null) {
                    send(receiver, "OnStorageCanceled", "");
                    return;
                }
                Uri tree = data.getData();
                if (!matches(tree, name)) throw new IOException("Choose the workspace folder in Documents");
                int flags = data.getFlags() & (Intent.FLAG_GRANT_READ_URI_PERMISSION | Intent.FLAG_GRANT_WRITE_URI_PERMISSION);
                if (flags != (Intent.FLAG_GRANT_READ_URI_PERMISSION | Intent.FLAG_GRANT_WRITE_URI_PERMISSION))
                    throw new IOException("The workspace requires read and write access");
                getActivity().getContentResolver().takePersistableUriPermission(tree, flags);
                StorageLoadingActivity.show(getActivity());
                prepare(getActivity().getApplicationContext(), tree, name, receiver, true);
            } catch (Exception error) { send(receiver, "OnStorageError", error.toString()); }
            finally { remove(); }
        }

        private void remove() {
            if (getFragmentManager() != null)
                getFragmentManager().beginTransaction().remove(this).commitAllowingStateLoss();
        }
    }

    private static void prepare(Context context, Uri tree, String name, String receiver,
                                boolean showLoading) {
        new Thread(() -> {
            try {
                String root = documentsRoot(name);
                String id = rootId(name);
                ArrayDeque<String[]> pending = new ArrayDeque<>();
                pending.add(new String[] {id, ""});
                HashSet<String> paths = new HashSet<>();
                int entries = 0;
                JSONArray files = new JSONArray();
                JSONArray directories = new JSONArray();
                ArrayList<String[]> unprepared = new ArrayList<>();
                int failed = 0;
                String firstFailure = "";
                while (!pending.isEmpty()) {
                    String[] parent = pending.removeFirst();
                    Uri children = DocumentsContract.buildChildDocumentsUriUsingTree(tree, parent[0]);
                    try (Cursor cursor = context.getContentResolver().query(children, new String[] {
                        DocumentsContract.Document.COLUMN_DOCUMENT_ID,
                        DocumentsContract.Document.COLUMN_DISPLAY_NAME,
                        DocumentsContract.Document.COLUMN_MIME_TYPE }, null, null, null)) {
                        if (cursor == null) throw new IOException("Folder provider returned no entries");
                        while (cursor.moveToNext()) {
                            String leaf = cursor.getString(1);
                            boolean directory = DocumentsContract.Document.MIME_TYPE_DIR.equals(cursor.getString(2));
                            // Adopt user inputs, not generated exports, captures, or rendered frames.
                            if (parent[1].isEmpty() && !(directory
                                ? "Media Library".equals(leaf) || "Plugins".equals(leaf)
                                    || "Scripts".equals(leaf) || "Sketches".equals(leaf) || "Fonts".equals(leaf)
                                : "Open Brush.cfg".equals(leaf))) continue;
                            try {
                                if (!validName(leaf)) throw new IOException("Invalid provider filename");
                                String relative = parent[1].isEmpty() ? leaf : parent[1] + "/" + leaf;
                                if (!paths.add(relative.toLowerCase(Locale.ROOT))) throw new IOException("Ambiguous workspace filenames");
                                String childId = cursor.getString(0);
                                if (!childId.equals(id + "/" + relative)) throw new IOException("Document escapes workspace root");
                                Uri document = DocumentsContract.buildDocumentUriUsingTree(tree, childId);
                                String canonical = new File(root, relative).getCanonicalPath();
                                if (!canonical.startsWith(root + "/")) throw new IOException("File escapes workspace root");
                                if (directory) {
                                    pending.add(new String[] {childId, relative});
                                    directories.put(canonical);
                                }
                                else {
                                    try {
                                        verifyPath(context, document, canonical);
                                        files.put(canonical);
                                    }
                                    catch (Exception error) { unprepared.add(new String[] {canonical, document.toString()}); }
                                }
                                entries++;
                            }
                            catch (Exception error) { if (failed++ == 0) firstFailure = error.toString(); }
                        }
                    }
                }
                if (!unprepared.isEmpty()) {
                    // Newly transferred generic files may not have a MediaStore row yet.
                    // Register only failed paths, then retry once on this worker thread.
                    CountDownLatch scanned = new CountDownLatch(unprepared.size());
                    MediaScannerConnection.scanFile(context,
                        unprepared.stream().map(file -> file[0]).toArray(String[]::new), null,
                        (path, uri) -> scanned.countDown());
                    scanned.await(30, TimeUnit.SECONDS);
                    for (String[] file : unprepared) {
                        try {
                            verifyPath(context, Uri.parse(file[1]), file[0]);
                            files.put(file[0]);
                        }
                        catch (Exception error) { if (failed++ == 0) firstFailure = error.toString(); }
                    }
                }
                verifyRootCapability(root);
                JSONObject result = new JSONObject();
                result.put("root", root);
                result.put("documents", entries);
                result.put("files", files);
                result.put("directories", directories);
                result.put("failed", failed);
                result.put("error", firstFailure);
                send(receiver, "OnStoragePrepared", result.toString());
            } catch (Exception error) { send(receiver, "OnStorageError", error.toString()); }
            finally { if (showLoading) StorageLoadingActivity.hide(); }
        }, "OBDS_Prepare").start();
    }

    // This includes a durable flush and can take seconds on newly mounted shared storage.
    // Keep it on the preparation worker so Unity's main thread can render the loading screen
    // while Android dismisses DocumentsUI and startup continues.
    private static void verifyRootCapability(String root) throws IOException {
        File capability = new File(root,
            ".obds-capability-" + UUID.randomUUID().toString().replace("-", ""));
        boolean created = false;
        try {
            if (!capability.createNewFile()) throw new IOException("Cannot create root capability file");
            created = true;
            try (FileOutputStream output = new FileOutputStream(capability)) {
                output.write(0x5a);
                output.flush();
                output.getFD().sync();
            }
            try (FileInputStream input = new FileInputStream(capability)) {
                if (input.read() != 0x5a) throw new IOException("Root capability read failed");
            }
        } finally {
            if (created && !capability.delete())
                throw new IOException("Cannot delete root capability file");
        }
    }

    private static void verifyPath(Context context, Uri document, String path) throws Exception {
        // Already readable files need no access preparation. Translation is not ownership.
        try (FileInputStream stream = new FileInputStream(path)) { return; }
        catch (IOException ignored) { }
        if (MediaStore.getMediaUri(context, document) == null) throw new IOException("No MediaStore URI for workspace file");
        try (FileInputStream stream = new FileInputStream(path)) { }
    }

    private static void send(String receiver, String method, String value) {
        UnityPlayer.UnitySendMessage(receiver, method, value);
    }
}
