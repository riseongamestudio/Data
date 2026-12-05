package com.riseon.datacloud;

import android.app.Activity;
import android.app.AlertDialog;
import android.util.Base64;
import com.google.android.gms.common.api.ApiException;
import com.google.android.gms.games.PlayGames;
import com.google.android.gms.games.SnapshotsClient;
import com.google.android.gms.games.snapshot.*;
import com.google.android.gms.tasks.Task;
import com.google.android.gms.tasks.Tasks;
import org.json.*;
import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import java.util.*;

public final class CloudBridge {
    private static AlertDialog activeDialog;
    public static void closeView() { AlertDialog dialog = activeDialog; activeDialog = null; if (dialog != null) dialog.getOwnerActivity().runOnUiThread(() -> dialog.cancel()); }
    public interface Callback { void complete(String data, String code, String domain, String vendorCode, String message, boolean dispatched); }
    private static final class Opened {
        SnapshotsClient client;
        SnapshotsClient.DataOrConflict<Snapshot> result;
        JSONObject json;
        List<Snapshot> snapshots = new ArrayList<>();
    }
    private static void fail(Callback callback, Exception error, boolean dispatched) {
        boolean offline = error instanceof java.io.IOException || error instanceof ApiException && ((ApiException)error).getStatusCode() == 7;
        callback.complete(null, dispatched ? "UnknownOutcome" : offline ? "Offline" : "Unavailable", error.getClass().getName(), error instanceof ApiException ? Integer.toString(((ApiException)error).getStatusCode()) : null, error.getMessage(), dispatched);
    }
    private static String hash(byte[] bytes) throws Exception {
        byte[] digest = MessageDigest.getInstance("SHA-256").digest(bytes);
        StringBuilder text = new StringBuilder(); for (byte value : digest) text.append(String.format(Locale.ROOT, "%02x", value & 255)); return text.toString();
    }
    private static Task<Opened> open(Activity activity, String filename) {
        SnapshotsClient client = PlayGames.getSnapshotsClient(activity);
        return client.load(true).continueWithTask(task -> {
            if (!task.isSuccessful()) throw task.getException();
            var annotated = task.getResult(); var buffer = annotated.get(); boolean found = false;
            try {
                if (annotated.isStale()) throw new java.io.IOException("Network preflight returned stale cache data.");
                for (SnapshotMetadata metadata : buffer) if (filename.equals(metadata.getUniqueName())) found = true;
            } finally { buffer.release(); }
            if (!found) {
                Opened empty = new Opened(); empty.client = client;
                empty.json = new JSONObject().put("context", "missing").put("missing", true).put("conflict", false).put("copies", new JSONArray());
                return Tasks.forResult(empty);
            }
            return client.open(filename, false, SnapshotsClient.RESOLUTION_POLICY_MANUAL).continueWith(open -> {
                if (!open.isSuccessful()) throw open.getException();
                Opened result = new Opened(); result.client = client; result.result = open.getResult();
                if (result.result.isConflict()) {
                    result.snapshots.add(result.result.getConflict().getSnapshot()); result.snapshots.add(result.result.getConflict().getConflictingSnapshot());
                } else result.snapshots.add(result.result.getData());
                try {
                    JSONArray copies = new JSONArray(); List<String> fingerprints = new ArrayList<>();
                    for (Snapshot snapshot : result.snapshots) {
                        SnapshotMetadata metadata = snapshot.getMetadata(); byte[] bytes = snapshot.getSnapshotContents().readFully();
                        String id = metadata.getSnapshotId();
                        copies.put(new JSONObject().put("id", id).put("data", Base64.encodeToString(bytes, Base64.NO_WRAP)).put("time", metadata.getLastModifiedTimestamp()));
                        fingerprints.add(id + ":" + hash(bytes));
                    }
                    Collections.sort(fingerprints);
                    result.json = new JSONObject().put("context", hash(String.join("|", fingerprints).getBytes(StandardCharsets.UTF_8))).put("missing", false).put("conflict", result.result.isConflict()).put("copies", copies);
                    return result;
                } catch (Exception error) { for (Snapshot snapshot : result.snapshots) client.discardAndClose(snapshot); throw error; }
            });
        });
    }
    private static Task<Void> close(Opened opened) {
        List<Task<?>> closing = new ArrayList<>(); for (Snapshot snapshot : opened.snapshots) closing.add(opened.client.discardAndClose(snapshot)); opened.snapshots.clear(); return Tasks.whenAll(closing);
    }
    public static void read(Activity activity, String filename, Callback callback) {
        open(activity, filename).addOnCompleteListener(task -> {
            if (!task.isSuccessful()) { fail(callback, task.getException(), false); return; }
            Opened opened = task.getResult();
            close(opened).addOnCompleteListener(closed -> { if (!closed.isSuccessful()) fail(callback, closed.getException(), false); else callback.complete(opened.json.toString(), null, null, null, null, false); });
        });
    }
    public static void write(Activity activity, String filename, String base64, String expected, String owner, Callback callback) {
        byte[] bytes = Base64.decode(base64, Base64.DEFAULT);
        open(activity, filename).addOnCompleteListener(task -> {
            if (!task.isSuccessful()) { fail(callback, task.getException(), false); return; }
            Opened opened = task.getResult();
            try {
                if (!expected.equals(opened.json.getString("context"))) { close(opened); callback.complete(null, "StaleContext", "PGS", null, "Remote candidates changed before dispatch.", false); return; }
                PlayGames.getPlayersClient(activity).getCurrentPlayer().addOnCompleteListener(player -> {
                    if (!player.isSuccessful()) { close(opened); fail(callback, player.getException(), false); return; }
                    if (!("Android:" + player.getResult().getPlayerId()).equals(owner)) { close(opened); callback.complete(null, "OwnerMismatch", "PGS", null, "Native player changed.", false); return; }
                    opened.client.getMaxDataSize().addOnCompleteListener(maximum -> {
                        if (!maximum.isSuccessful()) { close(opened); fail(callback, maximum.getException(), false); return; }
                        if (bytes.length > maximum.getResult()) { close(opened); callback.complete(null, "TooLarge", "PGS", null, "Envelope exceeds SnapshotsClient.getMaxDataSize().", false); return; }
                        if (opened.result == null) {
                            opened.client.open(filename, true, SnapshotsClient.RESOLUTION_POLICY_MANUAL).addOnCompleteListener(created -> {
                                if (!created.isSuccessful()) { fail(callback, created.getException(), false); return; }
                                opened.result = created.getResult();
                                // A create racing another device never proves remote absence.
                                if (opened.result.isConflict()) { opened.snapshots.add(opened.result.getConflict().getSnapshot()); opened.snapshots.add(opened.result.getConflict().getConflictingSnapshot()); close(opened); callback.complete(null, "StaleContext", "PGS", null, "Conflict appeared during create.", false); return; }
                                Snapshot snapshot = opened.result.getData(); opened.snapshots.add(snapshot);
                                try { if (snapshot.getSnapshotContents().readFully().length > 0) { close(opened); callback.complete(null, "StaleContext", "PGS", null, "A remote copy appeared during create.", false); return; } }
                                catch (Exception error) { close(opened); fail(callback, error, false); return; }
                                commit(opened, bytes, callback);
                            });
                        } else commit(opened, bytes, callback);
                    });
                });
            } catch (Exception error) { close(opened); fail(callback, error, false); }
        });
    }
    private static void commit(Opened opened, byte[] bytes, Callback callback) {
        Snapshot snapshot = opened.snapshots.get(0);
        try {
            if (!snapshot.getSnapshotContents().writeBytes(bytes)) throw new IllegalStateException("SnapshotContents.writeBytes rejected data.");
            SnapshotMetadataChange change = new SnapshotMetadataChange.Builder().build();
            if (opened.result.isConflict()) {
                opened.client.resolveConflict(opened.result.getConflict().getConflictId(), snapshot.getMetadata().getSnapshotId(), change, snapshot.getSnapshotContents()).addOnCompleteListener(resolved -> {
                    // Conflict resolution consumes the supplied contents. Never reuse that handle.
                    for (int index = 1; index < opened.snapshots.size(); index++) opened.client.discardAndClose(opened.snapshots.get(index)); opened.snapshots.clear();
                    if (!resolved.isSuccessful()) { fail(callback, resolved.getException(), true); return; }
                    var result = resolved.getResult();
                    if (result.isConflict()) {
                        opened.client.discardAndClose(result.getConflict().getSnapshot()); opened.client.discardAndClose(result.getConflict().getConflictingSnapshot());
                        callback.complete(null, "UnknownOutcome", "PGS", null, "A new native conflict requires safe reconciliation.", true); return;
                    }
                    opened.client.commitAndClose(result.getData(), change).addOnCompleteListener(committed -> { if (!committed.isSuccessful()) fail(callback, committed.getException(), true); else callback.complete("accepted", null, null, null, null, true); });
                });
            } else {
                opened.snapshots.clear();
                opened.client.commitAndClose(snapshot, change).addOnCompleteListener(committed -> { if (!committed.isSuccessful()) fail(callback, committed.getException(), true); else callback.complete("accepted", null, null, null, null, true); });
            }
        } catch (Exception error) { close(opened); fail(callback, error, false); }
    }
    public static void choose(Activity activity, String text, Callback callback) {
        activity.runOnUiThread(() -> {
            try {
                if (activeDialog != null) { callback.complete(null, "ViewError", "Android", "Busy", "A cloud dialog is already open.", false); return; }
                JSONObject data = new JSONObject(text); JSONArray clouds = data.getJSONArray("cloud"); int[] selected = {-1}; String[] choice = {"defer"};
                String[] rows = new String[clouds.length()]; for (int index = 0; index < rows.length; index++) rows[index] = "Đám mây " + (index + 1) + "\n" + clouds.getJSONObject(index).getString("text");
                AlertDialog dialog = new AlertDialog.Builder(activity).setTitle(data.getString("title"))
                    .setMessage("Máy này\n" + data.getString("local"))
                    .setPositiveButton("Máy này", (view, which) -> choice[0] = "local")
                    .setNegativeButton("Đám mây", (view, which) -> choice[0] = Integer.toString(selected[0]))
                    .setNeutralButton("Để sau", (view, which) -> choice[0] = "defer")
                    .setOnCancelListener(view -> choice[0] = "defer").create();
                // A second native list keeps every candidate visible while retaining the three explicit decisions.
                android.widget.LinearLayout body = new android.widget.LinearLayout(activity); body.setOrientation(android.widget.LinearLayout.VERTICAL);
                android.widget.TextView local = new android.widget.TextView(activity); local.setText("Máy này\n" + data.getString("local")); body.addView(local);
                android.widget.ListView list = new android.widget.ListView(activity); list.setChoiceMode(android.widget.ListView.CHOICE_MODE_SINGLE);
                list.setAdapter(new android.widget.ArrayAdapter<String>(activity, android.R.layout.simple_list_item_single_choice, rows)); body.addView(list);
                dialog.setOwnerActivity(activity); activeDialog = dialog; dialog.setOnDismissListener(view -> { if (activeDialog == dialog) activeDialog = null; callback.complete(choice[0], null, null, null, null, false); });
                dialog.setMessage(null); dialog.setView(body); dialog.setOnShowListener(view -> {
                    dialog.getButton(AlertDialog.BUTTON_POSITIVE).setEnabled(data.optBoolean("available")); dialog.getButton(AlertDialog.BUTTON_NEGATIVE).setEnabled(false);
                    list.setOnItemClickListener((parent, row, position, id) -> { selected[0] = position; dialog.getButton(AlertDialog.BUTTON_NEGATIVE).setEnabled(clouds.optJSONObject(position).optBoolean("available")); });
                }); dialog.show();
            } catch (Exception error) { fail(callback, error, false); }
        });
    }
}
