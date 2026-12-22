package com.riseon.datacloud;

import android.app.Activity;
import android.app.AlertDialog;
import android.util.Base64;
import com.google.android.gms.common.api.ApiException;
import com.google.android.gms.games.PlayGames;
import com.google.android.gms.games.SnapshotsClient;
import com.google.android.gms.games.snapshot.Snapshot;
import com.google.android.gms.games.snapshot.SnapshotContents;
import com.google.android.gms.games.snapshot.SnapshotMetadata;
import com.google.android.gms.games.snapshot.SnapshotMetadataChange;
import com.google.android.gms.tasks.Task;
import com.google.android.gms.tasks.Tasks;
import org.json.JSONArray;
import org.json.JSONObject;
import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import java.util.ArrayList;
import java.util.Collections;
import java.util.List;
import java.util.Locale;

public final class CloudBridge {
    public interface Callback { void complete(String data, String code, String domain, String vendorCode, String message, boolean dispatched); }

    // The names are DataCloudCode values.
    private static final class Fault extends Exception {
        final String code;
        Fault(String code, String message) { super(message); this.code = code; }
    }
    private static final class Opened {
        SnapshotsClient client;
        SnapshotsClient.DataOrConflict<Snapshot> result;
        final List<Snapshot> snapshots = new ArrayList<>();
        String context;
        JSONObject json;
    }

    private static void fail(Callback callback, Exception error, boolean dispatched) {
        String code = "Unavailable", vendor = null;
        if (error instanceof Fault) code = ((Fault)error).code;
        else if (error instanceof ApiException) {
            int status = ((ApiException)error).getStatusCode();
            vendor = Integer.toString(status);
            // CommonStatusCodes: NETWORK_ERROR 7, SIGN_IN_REQUIRED 4. GamesClientStatusCodes: network errors 26504 and 26506.
            if (status == 7 || status == 26504 || status == 26506) code = "Offline"; else if (status == 4) code = "NotSignedIn";
        }
        String message = error.getMessage();
        // Play Games gives the same answers to an account that may not use an unpublished configuration.
        if (code.equals("Offline")) message += " The device is offline, or the Play Games configuration is not published and this account is not one of its testers.";
        callback.complete(null, code, error.getClass().getSimpleName(), vendor, message, dispatched);
    }
    private static void done(Callback callback, String data) { callback.complete(data, null, null, null, null, false); }
    private static String hash(byte[] bytes) throws Exception {
        StringBuilder text = new StringBuilder();
        for (byte value : MessageDigest.getInstance("SHA-256").digest(bytes)) text.append(String.format(Locale.ROOT, "%02x", value & 255));
        return text.toString();
    }
    private static Task<String> currentPlayer(Activity activity) {
        return PlayGames.getPlayersClient(activity).getCurrentPlayer().onSuccessTask(player -> Tasks.forResult(player.getPlayerId()));
    }
    private static Task<Void> requirePlayer(Activity activity, String expected) {
        return currentPlayer(activity).onSuccessTask(player -> {
            if (!expected.equals(player)) throw new Fault("SessionChanged", "The Play Games player changed.");
            return Tasks.forResult(null);
        });
    }

    // Opens the save with every copy Play Games kept. The caller closes it.
    private static Task<Opened> open(Activity activity, String filename, String player) {
        SnapshotsClient client = PlayGames.getSnapshotsClient(activity);
        // Opening alone can answer from the device's cache. A forced list proves that the server was reached.
        return requirePlayer(activity, player).onSuccessTask(same -> client.load(true)).onSuccessTask(list -> {
            boolean found = false;
            try {
                if (list.isStale()) throw new Fault("Offline", "Play Games answered from its cache.");
                if (list.get() == null) throw new Fault("Unavailable", "Play Games returned no list of saves.");
                for (SnapshotMetadata metadata : list.get()) if (filename.equals(metadata.getUniqueName())) found = true;
            } finally { if (list.get() != null) list.get().release(); }
            Opened opened = new Opened();
            opened.client = client;
            if (!found) return describe(opened);
            return client.open(filename, false, SnapshotsClient.RESOLUTION_POLICY_MANUAL).onSuccessTask(result -> { take(opened, result); return describe(opened); });
        });
    }
    private static void take(Opened opened, SnapshotsClient.DataOrConflict<Snapshot> result) {
        opened.result = result;
        if (result.isConflict()) {
            opened.snapshots.add(result.getConflict().getSnapshot());
            opened.snapshots.add(result.getConflict().getConflictingSnapshot());
        } else opened.snapshots.add(result.getData());
    }
    private static Task<Opened> describe(Opened opened) {
        try {
            JSONArray copies = new JSONArray();
            List<String> marks = new ArrayList<>();
            for (Snapshot snapshot : opened.snapshots) {
                byte[] bytes = snapshot.getSnapshotContents().readFully();
                SnapshotMetadata metadata = snapshot.getMetadata();
                copies.put(new JSONObject().put("data", Base64.encodeToString(bytes, Base64.NO_WRAP)).put("time", metadata.getLastModifiedTimestamp()).put("device", metadata.getDeviceName()));
                marks.add(hash(bytes));
            }
            Collections.sort(marks);
            opened.context = marks.isEmpty() ? "missing" : hash(String.join("|", marks).getBytes(StandardCharsets.UTF_8));
            opened.json = new JSONObject().put("context", opened.context).put("copies", copies);
            return Tasks.forResult(opened);
        } catch (Exception error) { close(opened); return Tasks.forException(error); }
    }
    private static void close(Opened opened) {
        for (Snapshot snapshot : opened.snapshots) opened.client.discardAndClose(snapshot);
        opened.snapshots.clear();
    }

    public static void player(Activity activity, Callback callback) {
        currentPlayer(activity).addOnSuccessListener(player -> done(callback, player)).addOnFailureListener(error -> fail(callback, error, false));
    }
    public static void read(Activity activity, String filename, String player, Callback callback) {
        open(activity, filename, player).onSuccessTask(opened -> { close(opened); return Tasks.forResult(opened.json.toString()); })
            .addOnSuccessListener(text -> done(callback, text)).addOnFailureListener(error -> fail(callback, error, false));
    }
    public static void write(Activity activity, String filename, String base64, String expectedContext, String player, Callback callback) {
        byte[] bytes = Base64.decode(base64, Base64.DEFAULT);
        boolean[] dispatched = {false};
        open(activity, filename, player).onSuccessTask(opened -> {
            if (!expectedContext.equals(opened.context)) { close(opened); throw new Fault("SessionChanged", "The cloud save changed before the write."); }
            return opened.client.getMaxDataSize().continueWithTask(maximum -> {
                if (maximum.isSuccessful() && bytes.length <= maximum.getResult()) return Tasks.forResult(opened);
                close(opened);
                if (!maximum.isSuccessful()) throw maximum.getException();
                throw new Fault("TooLarge", "The save has " + bytes.length + " bytes. Play Games allows " + maximum.getResult() + ".");
            });
        }).onSuccessTask(opened -> {
            if (opened.result != null) return Tasks.forResult(opened);
            // Another device can create the save at this moment, so look at what was opened before writing over it.
            return opened.client.open(filename, true, SnapshotsClient.RESOLUTION_POLICY_MANUAL).onSuccessTask(created -> {
                take(opened, created);
                if (!created.isConflict() && created.getData().getSnapshotContents().readFully().length == 0) return Tasks.forResult(opened);
                close(opened);
                throw new Fault("SessionChanged", "Another device created the cloud save first.");
            });
        }).onSuccessTask(opened -> commit(opened, bytes, dispatched))
            .addOnSuccessListener(saved -> done(callback, "accepted")).addOnFailureListener(error -> fail(callback, error, dispatched[0]));
    }
    // Runs inside the task chain: an exception thrown in a listener would close the game.
    private static Task<Void> commit(Opened opened, byte[] bytes, boolean[] dispatched) throws Exception {
        SnapshotMetadataChange change = SnapshotMetadataChange.EMPTY_CHANGE;
        Snapshot target = opened.snapshots.get(0);
        // getConflict throws when there is no conflict.
        SnapshotsClient.SnapshotConflict conflict = opened.result.isConflict() ? opened.result.getConflict() : null;
        SnapshotContents contents = conflict == null ? target.getSnapshotContents() : conflict.getResolutionSnapshotContents();
        try {
            if (!contents.writeBytes(bytes)) throw new Fault("Unavailable", "Play Games did not take the save's content.");
        } catch (Exception error) { close(opened); throw error; }
        // Committing and resolving use up the opened copies.
        opened.snapshots.clear();
        dispatched[0] = true;
        if (conflict == null) return opened.client.commitAndClose(target, change).onSuccessTask(saved -> Tasks.forResult(null));
        return opened.client.resolveConflict(conflict.getConflictId(), target.getMetadata().getSnapshotId(), change, contents).onSuccessTask(result -> {
            Opened after = new Opened();
            after.client = opened.client;
            take(after, result);
            close(after);
            // With more than two devices the next conflict is reported by the next read.
            if (result.isConflict()) throw new Fault("SessionChanged", "Play Games reported another conflict.");
            return Tasks.forResult(null);
        });
    }

    private static AlertDialog activeDialog;
    public static void closeView() {
        AlertDialog dialog = activeDialog;
        if (dialog != null && dialog.getOwnerActivity() != null) dialog.getOwnerActivity().runOnUiThread(dialog::cancel);
    }
    private static String row(JSONObject save) throws Exception {
        String detail = save.getString("detail");
        return detail.isEmpty() ? save.getString("name") : save.getString("name") + "\n" + detail;
    }
    public static void choose(Activity activity, String text, Callback callback) {
        activity.runOnUiThread(() -> {
            try {
                if (activeDialog != null) throw new Fault("ViewError", "A cloud dialog is already open.");
                JSONObject data = new JSONObject(text), local = data.getJSONObject("local");
                JSONArray cloud = data.getJSONArray("cloud");
                String[] choice = {"later"};
                android.widget.LinearLayout body = new android.widget.LinearLayout(activity);
                body.setOrientation(android.widget.LinearLayout.VERTICAL);
                int side = Math.round(24 * activity.getResources().getDisplayMetrics().density);
                body.setPadding(side, side / 3, side, 0);
                android.widget.TextView message = new android.widget.TextView(activity);
                message.setText(data.getString("message"));
                message.setTextAppearance(android.R.style.TextAppearance_DeviceDefault_Small);
                body.addView(message);
                android.widget.ScrollView scroll = new android.widget.ScrollView(activity);
                scroll.addView(body);
                AlertDialog dialog = new AlertDialog.Builder(activity).setTitle(data.getString("title")).setView(scroll)
                    .setNeutralButton(data.getString("later"), null).create();
                for (int index = -1; index < cloud.length(); index++) {
                    JSONObject save = index < 0 ? local : cloud.getJSONObject(index);
                    String value = index < 0 ? "local" : Integer.toString(index);
                    android.widget.Button button = new android.widget.Button(activity);
                    button.setAllCaps(false);
                    button.setText(row(save));
                    button.setEnabled(save.getBoolean("available"));
                    button.setOnClickListener(view -> { choice[0] = value; dialog.dismiss(); });
                    body.addView(button);
                }
                dialog.setCanceledOnTouchOutside(false);
                dialog.setOwnerActivity(activity);
                dialog.setOnDismissListener(view -> { activeDialog = null; done(callback, choice[0]); });
                activeDialog = dialog;
                dialog.show();
            } catch (Exception error) { activeDialog = null; fail(callback, error, false); }
        });
    }
}