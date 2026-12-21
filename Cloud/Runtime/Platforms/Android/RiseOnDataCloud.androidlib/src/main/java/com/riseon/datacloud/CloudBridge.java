package com.riseon.datacloud;

import android.app.Activity;
import android.app.AlertDialog;
import android.util.Base64;
import android.content.pm.PackageManager;
import com.google.android.gms.auth.api.identity.AuthorizationRequest;
import com.google.android.gms.auth.api.identity.AuthorizationResult;
import com.google.android.gms.auth.api.identity.Identity;
import com.google.android.gms.common.api.ApiException;
import com.google.android.gms.common.api.Scope;
import com.google.android.gms.games.PlayGames;
import com.google.android.gms.games.SnapshotsClient;
import com.google.android.gms.games.snapshot.*;
import com.google.android.gms.tasks.Task;
import com.google.android.gms.tasks.Tasks;
import com.google.android.gms.tasks.TaskCompletionSource;
import org.json.*;
import javax.net.ssl.HttpsURLConnection;
import java.io.ByteArrayOutputStream;
import java.io.InputStream;
import java.net.URL;
import java.net.URLEncoder;
import java.nio.ByteBuffer;
import java.nio.charset.CodingErrorAction;
import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import java.util.*;
import java.util.concurrent.*;

public final class CloudBridge {
    // Keep the failure category with its read. A reason alone never grants identity or access.
    // Never include IDs, credentials, scopes, request/response data, URLs, or error text.
    enum ProofStage { APP_METADATA, AUTHORIZE, VERIFY_APPLICATION, LIST_SNAPSHOTS }
    enum ProofStatus { NONE, API, HTTP }
    enum ProofReason {
        INCOMPLETE, APP_METADATA_INVALID, AUTHORIZATION_FAILED, AUTHORIZATION_EMPTY,
        RESOLUTION_REQUIRED, SCOPE_MISSING, TOKEN_UNAVAILABLE, INPUT_INVALID,
        VERIFY_KIND_INVALID, VERIFY_OWNER_MISMATCH, LIST_KIND_INVALID,
        ITEMS_INVALID, ITEM_KIND_INVALID, MATCHING_SNAPSHOT_EXISTS,
        PAGE_TOKEN_INVALID, PAGE_TOKEN_REPEATED, PAGE_LIMIT,
        HTTP_STATUS, CONTENT_TYPE_INVALID, RESPONSE_TOO_LARGE, RESPONSE_MALFORMED,
        DEADLINE, HTTP_TIMEOUT, IO_FAILURE, LINKAGE_FAILURE, INTERNAL_FAILURE, VERIFIED_ABSENT
    }
    interface ProofLog { void write(String line); }
    static final class ProofTrace {
        final long started = System.nanoTime();
        final ProofLog output;
        ProofStage stage = ProofStage.APP_METADATA;
        ProofReason reason = ProofReason.INCOMPLETE;
        ProofStatus statusType = ProofStatus.NONE;
        int status = -1;
        boolean emitted;
        ProofTrace() { this(line -> android.util.Log.i("RiseOnCloudProof", line)); }
        ProofTrace(ProofLog output) { this.output = output; }
        synchronized void enter(ProofStage value) {
            if (emitted) return;
            stage = value; reason = ProofReason.INCOMPLETE; statusType = ProofStatus.NONE; status = -1;
        }
        synchronized void note(ProofReason value) { if (!emitted) reason = value; }
        synchronized void status(ProofStatus type, int value) {
            if (emitted) return;
            statusType = type;
            status = type == ProofStatus.HTTP ? (value >= 100 && value <= 599 ? value : -1) :
                type == ProofStatus.API ? (value >= -1 && value <= 65535 ? value : -1) : -1;
        }
        synchronized void exception(Throwable error) {
            if (emitted || reason != ProofReason.INCOMPLETE) return;
            if (error instanceof ApiException) status(ProofStatus.API, ((ApiException)error).getStatusCode());
            reason = error instanceof ApiException && stage == ProofStage.AUTHORIZE ? ProofReason.AUTHORIZATION_FAILED :
                error instanceof TimeoutException ? ProofReason.DEADLINE :
                error instanceof java.net.SocketTimeoutException ? ProofReason.HTTP_TIMEOUT :
                error instanceof java.nio.charset.CharacterCodingException ? ProofReason.RESPONSE_MALFORMED :
                error instanceof java.io.IOException ? ProofReason.IO_FAILURE :
                error instanceof LinkageError ? ProofReason.LINKAGE_FAILURE :
                error instanceof JSONException || error instanceof IllegalArgumentException ? ProofReason.RESPONSE_MALFORMED : ProofReason.INTERNAL_FAILURE;
        }
        synchronized void emit(ProofReason terminal) {
            if (emitted) return;
            if (terminal != null) reason = terminal;
            if (reason == ProofReason.INCOMPLETE) reason = ProofReason.INTERNAL_FAILURE;
            emitted = true;
            long elapsed = Math.max(0, TimeUnit.NANOSECONDS.toMillis(System.nanoTime() - started));
            String line = "stage=" + stage.name() + " reason=" + reason.name() +
                " statusType=" + statusType.name() + " status=" + status + " elapsedMs=" + elapsed;
            try { output.write(line); } catch (RuntimeException | LinkageError ignored) { /* Diagnostics cannot change the result. */ }
        }
    }
    static final class ProofResult {
        final boolean absent;
        final ProofReason reason;
        ProofResult(boolean verified, ProofReason reason) {
            this.absent = verified && reason == ProofReason.VERIFIED_ABSENT;
            this.reason = this.absent ? reason : reason == ProofReason.VERIFIED_ABSENT || reason == ProofReason.INCOMPLETE
                ? ProofReason.INTERNAL_FAILURE : reason;
        }
    }
    private static void finishProof(TaskCompletionSource<ProofResult> completed, boolean value, ProofTrace trace, ProofReason terminal) {
        synchronized (trace) {
            ProofResult result = new ProofResult(value, terminal != null ? terminal : trace.reason);
            if (completed.trySetResult(result)) trace.emit(result.reason);
        }
    }
    static ProofReason silentProofDenial(boolean resolution, List<String> scopes, String token) {
        if (resolution) return ProofReason.RESOLUTION_REQUIRED;
        if (scopes == null || !scopes.contains(GAMES_SCOPE) || !scopes.contains(APP_DATA_SCOPE)) return ProofReason.SCOPE_MISSING;
        if (!validBearer(token)) return ProofReason.TOKEN_UNAVAILABLE;
        return null;
    }
    // This UI is outside the read deadline. The caller must re-open storage and
    // perform a fresh owner-bound read even after Google reports success.
    // Owned by a single Boot attempt. Only Java can take the bearer, never Unity.
    // The retry still has to verify the application, player and all snapshot pages.
    public static final class ReadGrant {
        private String player, bearer;
        private boolean closed;
        public ReadGrant() {}
        private synchronized boolean save(String expected, AuthorizationResult result) {
            if (closed || bearer != null || result == null || expected == null || expected.isEmpty() ||
                !silentProofAllowed(result.hasResolution(), result.getGrantedScopes(), result.getAccessToken())) return false;
            player = expected;
            bearer = result.getAccessToken();
            return true;
        }
        private synchronized String take(String expected) {
            String value = player != null && player.equals(expected) ? bearer : null;
            close();
            return value;
        }
        public synchronized void close() { closed = true; player = null; bearer = null; }
    }
    private static GrantRequest activeGrant;
    private static final class GrantRequest {
        final String player, id;
        final Callback callback;
        GrantActivity view;
        final ReadGrant grant;
        GrantRequest(String player, String id, ReadGrant grant, Callback callback) {
            this.player = player; this.id = id; this.grant = grant; this.callback = callback;
        }
        void finish(boolean authorized) {
            if (activeGrant != this) return;
            activeGrant = null;
            if (!authorized) grant.close();
            if (view != null && !view.isFinishing()) view.finish();
            view = null;
            callback.complete(authorized ? "granted" : "closed", null, null, null, null, false);
        }
    }
    public static void requestAccess(Activity activity, String player, String id, ReadGrant grant, Callback callback) {
        activity.runOnUiThread(() -> {
            if (activeGrant != null || activity.isFinishing() || activity.isDestroyed()) {
                callback.complete("closed", null, null, null, null, false); return;
            }
            GrantRequest request = new GrantRequest(player, id, grant, callback);
            activeGrant = request;
            try {
                activity.startActivity(new android.content.Intent(activity, GrantActivity.class).putExtra("request", id));
                new android.os.Handler(android.os.Looper.getMainLooper()).postDelayed(() -> {
                    if (request.view == null) request.finish(false);
                }, 10000);
            } catch (RuntimeException | LinkageError error) { request.finish(false); }
        });
    }
    public static void cancelAccess(String id) {
        new android.os.Handler(android.os.Looper.getMainLooper()).post(() -> {
            if (activeGrant != null && activeGrant.id.equals(id)) activeGrant.finish(false);
        });
    }
    public static final class GrantActivity extends Activity {
        private static final int GRANT = 1901;
        private GrantRequest request;
        private AlertDialog prompt;
        private boolean owns() {
            return request != null && activeGrant == request && request.view == this && !isFinishing() && !isDestroyed();
        }
        @Override protected void onCreate(android.os.Bundle state) {
            super.onCreate(state);
            GrantRequest current = activeGrant;
            if (current == null || !current.id.equals(getIntent().getStringExtra("request")) || current.view != null) {
                finish(); return;
            }
            request = current; current.view = this;
            if (state != null) { request.finish(false); return; }
            try {
                prompt = new AlertDialog.Builder(this)
                    .setTitle("Check saved progress")
                    .setMessage("Google needs permission to access this game's hidden data in Google Drive. Use the account linked to your Play Games profile. This check only reads saved progress.")
                    .setNegativeButton(android.R.string.cancel, (dialog, button) -> request.finish(false))
                    .setPositiveButton("Continue with Google", (dialog, button) -> authorize())
                    .setOnCancelListener(dialog -> request.finish(false)).show();
            } catch (RuntimeException | LinkageError error) { request.finish(false); }
        }
        private void authorize() {
            if (!owns()) return;
            try {
                PlayGames.getPlayersClient(this).getCurrentPlayer().addOnCompleteListener(player -> {
                    if (!owns()) return;
                    try {
                        if (!player.isSuccessful() || !request.player.equals(player.getResult().getPlayerId())) {
                            request.finish(false); return;
                        }
                        Identity.getAuthorizationClient(this).authorize(gamesRequest()).addOnCompleteListener(task -> {
                            if (!owns()) return;
                            try {
                                if (!task.isSuccessful()) { request.finish(false); return; }
                                AuthorizationResult result = task.getResult();
                                if (result.hasResolution()) {
                                    waitingForGoogle = true;
                                    startIntentSenderForResult(result.getPendingIntent().getIntentSender(), GRANT, null, 0, 0, 0);
                                } else accept(result);
                            } catch (Exception | LinkageError error) { request.finish(false); }
                        });
                    } catch (RuntimeException | LinkageError error) { request.finish(false); }
                });
                new android.os.Handler(android.os.Looper.getMainLooper()).postDelayed(() -> {
                    if (owns() && !waitingForGoogle) request.finish(false);
                }, 12000);
            } catch (RuntimeException | LinkageError error) { request.finish(false); }
        }
        private boolean waitingForGoogle;
        @Override protected void onActivityResult(int code, int resultCode, android.content.Intent data) {
            super.onActivityResult(code, resultCode, data);
            if (!owns() || code != GRANT) return;
            if (resultCode != RESULT_OK || data == null) { request.finish(false); return; }
            try { accept(Identity.getAuthorizationClient(this).getAuthorizationResultFromIntent(data)); }
            catch (Exception | LinkageError error) { request.finish(false); }
        }
        private void accept(AuthorizationResult result) {
            if (owns()) request.finish(request.grant.save(request.player, result));
        }
        @Override protected void onDestroy() {
            if (prompt != null) prompt.dismiss();
            if (request != null && request.view == this) request.finish(false);
            super.onDestroy();
        }
    }
    private static AuthorizationRequest gamesRequest() {
        return AuthorizationRequest.builder().setRequestedScopes(Arrays.asList(new Scope(GAMES_SCOPE), new Scope(APP_DATA_SCOPE))).build();
    }
    private static AlertDialog activeDialog;
    private static final String GAMES_SCOPE = "https://www.googleapis.com/auth/games_lite";
    // The REST snapshot list can reject a Games-only token even after applications.verify succeeds.
    private static final String APP_DATA_SCOPE = "https://www.googleapis.com/auth/drive.appdata";
    private static final long ABSENCE_TIMEOUT_MS = 8000;
    private static final ExecutorService absenceWorkers = Executors.newFixedThreadPool(2, runnable -> {
        Thread thread = new Thread(runnable, "RiseOnCloudReadProof"); thread.setDaemon(true); return thread;
    });
    private static final ScheduledExecutorService absenceDeadlines = Executors.newSingleThreadScheduledExecutor(runnable -> {
        Thread thread = new Thread(runnable, "RiseOnCloudReadDeadline"); thread.setDaemon(true); return thread;
    });
    public static void closeView() { AlertDialog dialog = activeDialog; activeDialog = null; if (dialog != null) dialog.getOwnerActivity().runOnUiThread(() -> dialog.cancel()); }
    public interface Callback { void complete(String data, String code, String domain, String vendorCode, String message, boolean dispatched); }
    private static final class Opened {
        SnapshotsClient client;
        SnapshotsClient.DataOrConflict<Snapshot> result;
        JSONObject json;
        boolean freshMissing;
        List<Snapshot> snapshots = new ArrayList<>();
    }
    private static void fail(Callback callback, Exception error, boolean dispatched) {
        boolean offline = error instanceof ApiException && ((ApiException)error).getStatusCode() == 7;
        callback.complete(null, dispatched ? "UnknownOutcome" : offline ? "Offline" : "Unavailable", error.getClass().getName(), error instanceof ApiException ? Integer.toString(((ApiException)error).getStatusCode()) : null, error.getMessage(), dispatched);
    }
    private static String hash(byte[] bytes) throws Exception {
        byte[] digest = MessageDigest.getInstance("SHA-256").digest(bytes);
        StringBuilder text = new StringBuilder(); for (byte value : digest) text.append(String.format(Locale.ROOT, "%02x", value & 255)); return text.toString();
    }
    private static Task<Opened> open(Activity activity, String filename) { return open(activity, filename, null); }
    private static Task<Opened> open(Activity activity, String filename, String expectedPlayer) {
        SnapshotsClient client = PlayGames.getSnapshotsClient(activity);
        return client.load(true).continueWithTask(task -> {
            if (!task.isSuccessful()) throw task.getException();
            var annotated = task.getResult(); var buffer = annotated.get(); boolean found = false;
            try {
                if (annotated.isStale()) throw new IllegalStateException("Network preflight returned stale cache data.");
                for (SnapshotMetadata metadata : buffer) if (filename.equals(metadata.getUniqueName())) {
                    if (expectedPlayer != null && (metadata.getOwner() == null || !expectedPlayer.equals(metadata.getOwner().getPlayerId())))
                        throw new SecurityException("Snapshot metadata belongs to a different player.");
                    found = true;
                }
            } finally { buffer.release(); }
            if (!found) {
                Opened empty = new Opened(); empty.client = client;
                empty.freshMissing = true;
                empty.json = new JSONObject().put("context", "missing").put("missing", true).put("conflict", false).put("copies", new JSONArray());
                return Tasks.forResult(empty);
            }
            return client.open(filename, false, SnapshotsClient.RESOLUTION_POLICY_MANUAL).continueWithTask(open -> {
                if (!open.isSuccessful()) throw open.getException();
                Opened result = new Opened(); result.client = client; result.result = open.getResult();
                try {
                    if (result.result.isConflict()) {
                        result.snapshots.add(result.result.getConflict().getSnapshot()); result.snapshots.add(result.result.getConflict().getConflictingSnapshot());
                    } else result.snapshots.add(result.result.getData());
                    JSONArray copies = new JSONArray(); List<String> fingerprints = new ArrayList<>();
                    for (Snapshot snapshot : result.snapshots) {
                        SnapshotMetadata metadata = snapshot.getMetadata();
                        if (expectedPlayer != null && (metadata.getOwner() == null || !expectedPlayer.equals(metadata.getOwner().getPlayerId())))
                            throw new SecurityException("Snapshot data belongs to a different player.");
                        byte[] bytes = snapshot.getSnapshotContents().readFully();
                        String id = metadata.getSnapshotId();
                        copies.put(new JSONObject().put("id", id).put("data", Base64.encodeToString(bytes, Base64.NO_WRAP)).put("time", metadata.getLastModifiedTimestamp()));
                        fingerprints.add(id + ":" + hash(bytes));
                    }
                    Collections.sort(fingerprints);
                    result.json = new JSONObject().put("context", hash(String.join("|", fingerprints).getBytes(StandardCharsets.UTF_8))).put("missing", false).put("conflict", result.result.isConflict()).put("copies", copies);
                    return Tasks.forResult(result);
                } catch (Exception error) {
                    // Keep the original read failure, but settle every acquired handle
                    // before completing the failed operation. One close cannot skip others.
                    return close(result).continueWithTask(closed -> {
                        if (!closed.isSuccessful() && closed.getException() != error) error.addSuppressed(closed.getException());
                        return Tasks.forException(error);
                    });
                }
            });
        });
    }
    // A native empty list has no owner. Only an independent, application-verified
    // bearer credential and complete REST enumeration can add this per-read flag.
    // No PendingIntent is ever launched, token exchanged, or snapshot created here.
    private static Task<ProofResult> confirmMissing(Activity activity, String filename, String expectedPlayer, ReadGrant grant) {
        TaskCompletionSource<ProofResult> completed = new TaskCompletionSource<>();
        ProofTrace trace = new ProofTrace();
        long deadline = System.nanoTime() + TimeUnit.MILLISECONDS.toNanos(ABSENCE_TIMEOUT_MS);
        ScheduledFuture<?> timer = absenceDeadlines.schedule(() -> finishProof(completed, false, trace, ProofReason.DEADLINE), ABSENCE_TIMEOUT_MS, TimeUnit.MILLISECONDS);
        try {
            Object value = activity.getPackageManager().getApplicationInfo(activity.getPackageName(), PackageManager.GET_META_DATA)
                .metaData.get("com.google.android.gms.games.APP_ID");
            String appId = value instanceof String ? (String)value : null;
            if (appId == null || !appId.matches("[0-9]{1,40}")) {
                finishProof(completed, false, trace, ProofReason.APP_METADATA_INVALID); timer.cancel(false); return completed.getTask();
            }
            trace.enter(ProofStage.AUTHORIZE);
            if (grant != null) {
                String bearer = grant.take(expectedPlayer);
                if (bearer == null) {
                    finishProof(completed, false, trace, ProofReason.TOKEN_UNAVAILABLE);
                    timer.cancel(false);
                } else checkGrantedRead(appId, filename, expectedPlayer, bearer, deadline, completed, trace, timer);
                return completed.getTask();
            }
            AuthorizationRequest request = gamesRequest();
            Identity.getAuthorizationClient(activity).authorize(request).addOnCompleteListener(authorization -> {
                if (completed.getTask().isComplete()) return;
                try {
                    AuthorizationResult result = authorization.isSuccessful() ? authorization.getResult() : null;
                    if (!authorization.isSuccessful()) {
                        Exception error = authorization.getException();
                        if (error instanceof ApiException) trace.status(ProofStatus.API, ((ApiException)error).getStatusCode());
                        finishProof(completed, false, trace, ProofReason.AUTHORIZATION_FAILED); timer.cancel(false); return;
                    }
                    if (result == null) {
                        finishProof(completed, false, trace, ProofReason.AUTHORIZATION_EMPTY); timer.cancel(false); return;
                    }
                    ProofReason denial = silentProofDenial(result.hasResolution(), result.getGrantedScopes(), result.getAccessToken());
                    if (denial != null) {
                        finishProof(completed, false, trace, denial); timer.cancel(false); return;
                    }
                    checkGrantedRead(appId, filename, expectedPlayer, result.getAccessToken(), deadline, completed, trace, timer);
                } catch (Exception | LinkageError error) { trace.exception(error); finishProof(completed, false, trace, null); timer.cancel(false); }
            });
        } catch (Exception | LinkageError error) { trace.exception(error); finishProof(completed, false, trace, null); timer.cancel(false); }
        return completed.getTask();
    }
    private static void checkGrantedRead(String appId, String filename, String expectedPlayer, String token,
            long deadline, TaskCompletionSource<ProofResult> completed, ProofTrace trace, ScheduledFuture<?> timer) {
        absenceWorkers.execute(() -> {
            boolean absent = false;
            try {
                if (!completed.getTask().isComplete())
                    absent = verifyMissing(appId, filename, expectedPlayer, token, deadline,
                        (path, bearer, until) -> proofGet(path, bearer, until, trace), trace);
            } catch (Exception | LinkageError error) { trace.exception(error); }
            boolean timely = System.nanoTime() - deadline < 0;
            finishProof(completed, absent && timely, trace, !timely ? ProofReason.DEADLINE : null); timer.cancel(false);
        });
    }
    interface ProofHttp { JSONObject get(String path, String bearer, long deadline) throws Exception; }
    static boolean silentProofAllowed(boolean resolution, List<String> scopes, String token) {
        return silentProofDenial(resolution, scopes, token) == null;
    }
    private static boolean validBearer(String token) {
        return token != null && !token.isEmpty() && token.length() <= 16384 && token.matches("[A-Za-z0-9._~+/=-]+");
    }
    private static String requiredString(JSONObject json, String key) throws Exception {
        Object value = json.get(key);
        if (!(value instanceof String) || ((String)value).trim().isEmpty()) throw new IllegalArgumentException("Incomplete proof response.");
        return (String)value;
    }
    private static void proofTime(long deadline) throws Exception {
        if (System.nanoTime() - deadline >= 0) throw new TimeoutException("Read proof deadline elapsed.");
    }
    private static String encode(String value) throws Exception { return URLEncoder.encode(value, "UTF-8").replace("+", "%20"); }
    static boolean verifyMissing(String appId, String filename, String player, String token, long deadline, ProofHttp http) throws Exception {
        return verifyMissing(appId, filename, player, token, deadline, http, new ProofTrace(line -> {}));
    }
    static boolean verifyMissing(String appId, String filename, String player, String token, long deadline, ProofHttp http, ProofTrace trace) throws Exception {
        proofTime(deadline);
        if (appId == null || !appId.matches("[0-9]{1,40}") || filename == null || filename.trim().isEmpty() || filename.length() > 1024 ||
            player == null || player.trim().isEmpty() || player.length() > 512 || !validBearer(token)) { trace.note(ProofReason.INPUT_INVALID); return false; }
        trace.enter(ProofStage.VERIFY_APPLICATION);
        JSONObject identity = http.get("applications/" + encode(appId) + "/verify", token, deadline);
        proofTime(deadline);
        if (!"games#applicationVerifyResponse".equals(requiredString(identity, "kind"))) { trace.note(ProofReason.VERIFY_KIND_INVALID); return false; }
        if (!player.equals(requiredString(identity, "player_id"))) { trace.note(ProofReason.VERIFY_OWNER_MISMATCH); return false; }
        String pageToken = null;
        Set<String> seen = new HashSet<>();
        for (int page = 0; page < 64; page++) {
            proofTime(deadline);
            trace.enter(ProofStage.LIST_SNAPSHOTS);
            String path = "players/" + encode(player) + "/snapshots?maxResults=25" +
                (pageToken == null ? "" : "&pageToken=" + encode(pageToken));
            JSONObject list = http.get(path, token, deadline);
            proofTime(deadline);
            if (!"games#snapshotListResponse".equals(requiredString(list, "kind"))) { trace.note(ProofReason.LIST_KIND_INVALID); return false; }
            if (list.has("items")) {
                Object rows = list.get("items");
                if (!(rows instanceof JSONArray)) { trace.note(ProofReason.ITEMS_INVALID); return false; }
                JSONArray snapshots = (JSONArray)rows;
                if (snapshots.length() > 1000) { trace.note(ProofReason.ITEMS_INVALID); return false; }
                for (int row = 0; row < snapshots.length(); row++) {
                    JSONObject snapshot = snapshots.getJSONObject(row);
                    if (!"games#snapshot".equals(requiredString(snapshot, "kind"))) { trace.note(ProofReason.ITEM_KIND_INVALID); return false; }
                    requiredString(snapshot, "id");
                    if (filename.equals(requiredString(snapshot, "uniqueName"))) { trace.note(ProofReason.MATCHING_SNAPSHOT_EXISTS); return false; }
                }
            }
            if (!list.has("nextPageToken")) { proofTime(deadline); trace.note(ProofReason.VERIFIED_ABSENT); return true; }
            pageToken = requiredString(list, "nextPageToken");
            if (pageToken.length() > 8192) { trace.note(ProofReason.PAGE_TOKEN_INVALID); return false; }
            if (!seen.add(pageToken)) { trace.note(ProofReason.PAGE_TOKEN_REPEATED); return false; }
        }
        trace.note(ProofReason.PAGE_LIMIT); return false;
    }
    private static JSONObject proofGet(String path, String token, long deadline) throws Exception {
        return proofGet(path, token, deadline, new ProofTrace(line -> {}));
    }
    static JSONObject proofGet(String path, String token, long deadline, ProofTrace trace) throws Exception {
        proofTime(deadline);
        HttpsURLConnection connection = (HttpsURLConnection)new URL("https://games.googleapis.com/games/v1/" + path).openConnection();
        try {
            // A cold listing may take longer than the application check. Share one deadline
            // across both requests and every page instead of imposing a shorter per-call limit.
            int timeout = (int)Math.max(1, Math.min(ABSENCE_TIMEOUT_MS, TimeUnit.NANOSECONDS.toMillis(deadline - System.nanoTime())));
            connection.setConnectTimeout(timeout); connection.setReadTimeout(timeout);
            connection.setInstanceFollowRedirects(false); connection.setUseCaches(false);
            connection.setRequestMethod("GET"); connection.setRequestProperty("Accept", "application/json");
            connection.setRequestProperty("Authorization", "Bearer " + token);
            int responseCode = connection.getResponseCode();
            trace.status(ProofStatus.HTTP, responseCode);
            if (responseCode != 200) { trace.note(ProofReason.HTTP_STATUS); throw new IllegalStateException("Read proof was unavailable."); }
            String type = connection.getContentType();
            if (type == null || !"application/json".equals(type.split(";", 2)[0].trim().toLowerCase(Locale.ROOT)))
                { trace.note(ProofReason.CONTENT_TYPE_INVALID); throw new IllegalStateException("Read proof response was not JSON."); }
            ByteArrayOutputStream bytes = new ByteArrayOutputStream();
            try (InputStream stream = connection.getInputStream()) {
                byte[] chunk = new byte[4096]; int count;
                while (true) {
                    proofTime(deadline); count = stream.read(chunk); if (count < 0) break;
                    if (bytes.size() + count > 262144) { trace.note(ProofReason.RESPONSE_TOO_LARGE); throw new IllegalStateException("Read proof response exceeded its limit."); }
                    bytes.write(chunk, 0, count);
                }
            }
            proofTime(deadline);
            String text = StandardCharsets.UTF_8.newDecoder().onMalformedInput(CodingErrorAction.REPORT)
                .onUnmappableCharacter(CodingErrorAction.REPORT).decode(ByteBuffer.wrap(bytes.toByteArray())).toString();
            JSONTokener parser = new JSONTokener(text); Object value = parser.nextValue();
            if (!(value instanceof JSONObject) || parser.nextClean() != 0) { trace.note(ProofReason.RESPONSE_MALFORMED); throw new IllegalStateException("Malformed read proof response."); }
            return (JSONObject)value;
        } finally { connection.disconnect(); }
    }
    private static Task<Void> close(Opened opened) {
        List<Snapshot> acquired = new ArrayList<>(opened.snapshots);
        opened.snapshots.clear();
        List<Task<?>> closing = new ArrayList<>();
        for (Snapshot snapshot : acquired) {
            if (snapshot == null) continue;
            try {
                Task<?> operation = opened.client.discardAndClose(snapshot);
                closing.add(operation != null ? operation : Tasks.forException(new IllegalStateException("Snapshot close returned no task.")));
            } catch (Exception error) { closing.add(Tasks.forException(error)); }
        }
        return Tasks.whenAll(closing);
    }
    public static void identitySet(Activity activity, Callback callback) {
        PlayGames.getPlayersClient(activity).getCurrentPlayer().addOnCompleteListener(task -> {
            if (!task.isSuccessful()) { fail(callback, task.getException(), false); return; }
            try {
                String id = task.getResult().getPlayerId();
                if (id == null || id.trim().isEmpty()) throw new SecurityException("No current PGS player.");
                callback.complete(new JSONObject().put("player", id).put("principal", "pgs:" + id).toString(), null, null, null, null, false);
            } catch (Exception error) { fail(callback, error, false); }
        });
    }
    public static void readSet(Activity activity, String filename, String expectedPlayer, Callback callback) {
        readSetWithGrant(activity, filename, expectedPlayer, null, callback);
    }
    public static void readSetWithGrant(Activity activity, String filename, String expectedPlayer, ReadGrant grant, Callback callback) {
        PlayGames.getPlayersClient(activity).getCurrentPlayer().addOnCompleteListener(before -> {
            if (!before.isSuccessful()) { fail(callback, before.getException(), false); return; }
            try {
            if (!expectedPlayer.equals(before.getResult().getPlayerId())) { callback.complete(null, "OwnerMismatch", "PGS", null, "Player changed before read.", false); return; }
            open(activity, filename, expectedPlayer).addOnCompleteListener(task -> {
                if (!task.isSuccessful()) { fail(callback, task.getException(), false); return; }
                Opened opened = task.getResult();
                close(opened).addOnCompleteListener(closed -> {
                    if (!closed.isSuccessful()) { fail(callback, closed.getException(), false); return; }
                    Task<ProofResult> proof = opened.freshMissing ? confirmMissing(activity, filename, expectedPlayer, grant) : Tasks.forResult(null);
                    proof.addOnCompleteListener(verified -> {
                    // Failure leaves the original missing/unknown result untouched.
                    try {
                        ProofResult result = verified.isSuccessful() ? verified.getResult() : null;
                        if (result != null && result.absent) opened.json.put("verifiedMissingPlayer", expectedPlayer);
                        else if (result != null) opened.json.put("proofFailure", result.reason.name());
                    } catch (Exception ignored) { /* Optional proof never changes recovery failure semantics. */ }
                    PlayGames.getPlayersClient(activity).getCurrentPlayer().addOnCompleteListener(after -> {
                        if (!after.isSuccessful()) { fail(callback, after.getException(), false); return; }
                        try {
                        if (!expectedPlayer.equals(after.getResult().getPlayerId())) { callback.complete(null, "OwnerMismatch", "PGS", null, "Player changed during read.", false); return; }
                        callback.complete(opened.json.toString(), null, null, null, null, false);
                        } catch (Exception error) { fail(callback, error, false); }
                    });
                    });
                });
            });
            } catch (Exception error) { fail(callback, error, false); }
        });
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
