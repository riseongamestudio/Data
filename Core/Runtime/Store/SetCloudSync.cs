using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace RiseOn.Data {
    internal enum SetSyncStep {
        Ready, Bind, Upload, Acknowledge, Download, Conflict, Rebase, Merge, Deferred,
        Retry, Uncertain, Stale, Foreign, Invalid, Unsupported, TooLarge, Rejected, Reconciled
    }
    internal enum SetChoice { Defer, KeepLocal, TakeRemote, Merge }
    internal enum SetReadKind { Unknown, ConfirmedAbsent, Single, NativeConflict }
    internal enum SetReply { Unknown, SdkAccepted, TerminalNotApplied }

    // Writes one save set over the exact remote state that was read. Play Games and GameKit do not compare and
    // write in one step: they keep both versions when two devices race, and the next read returns the conflict.
    internal interface IConditionalSetProvider {
        // Must refuse when the account or the remote state differs from the request.
        Task<SetReply> CompareAndWriteAsync(SetCloudSync.Request request);
        // Asked only after a fresh read did not show the attempt. True when no write of it is still running.
        Task<bool> PermanentlyRejectedAsync(string owner, Guid attempt, SetHead payload);
    }

    // Returns the exact bytes of an attempt the service accepted, even if another device has replaced them since.
    // Null means it was not accepted, or that nobody knows.
    internal interface ISetAppliedReadback {
        Task<byte[]> ReadAppliedAsync(string owner, Guid attempt, SetHead payload, int byteLimit);
    }

    // Replaces every version of a conflict by one. It must refuse when the set of versions changed since the read.
    internal interface IConditionalSetBranchProvider {
        Task<SetReply> CompareBranchesAndWriteAsync(SetCloudSync.Request request);
    }

    // The account is a canonical, namespace-qualified provider + player + cloud identity.
    // Never include an installation, local device or transient session identifier in it.
    internal sealed class SetCloudSync {
        internal sealed class Actor : IDisposable {
            internal readonly string Owner;
            internal readonly SaveSetCodec Codec;
            internal readonly IConditionalSetProvider Provider;
            internal bool Closed { get; private set; }
            internal bool Claimed;
            internal Actor(byte[] account, byte[] material, Guid game, Guid key, int budget, IConditionalSetProvider provider) {
                if (account == null || account.Length == 0) throw new ArgumentException("Account is missing.");
                var identity = (byte[])account.Clone();
                Owner = SetHead.Hash(identity);
                Codec = SaveSetCodec.Cloud(material, game, key, budget, identity);
                Provider = provider;
            }
            // The host must drain any active codec work before disposal.
            public void Dispose() { Closed = true; Codec.Dispose(); }
        }
        internal sealed class Ticket {
            internal readonly Actor Actor;
            internal bool Consumed;
            internal Ticket(Actor actor) { Actor = actor; }
        }
        internal sealed class Branch {
            internal readonly SaveSet Value;
            internal readonly SetHead Head;
            internal readonly string Digest, Issue;
            private readonly byte[] bytes;
            internal byte[] Bytes => (byte[])bytes.Clone();
            internal Branch(Actor actor, byte[] data) {
                bytes = (byte[])data.Clone(); Digest = SetHead.Hash(bytes);
                try { Value = actor.Codec.Open(bytes); Head = new SetHead(Value.Version, Digest); }
                catch (Exception error) when (error is InvalidDataException || error is System.Security.Cryptography.CryptographicException || error is NotSupportedException) {
                    Issue = error.Message;
                }
            }
        }
        internal sealed class Remote {
            internal readonly Ticket Ticket;
            internal readonly string Context;
            internal readonly SetReadKind Kind;
            internal readonly SaveSet Value;
            internal readonly SetHead Head;
            internal readonly Branch[] Branches;
            internal Remote(Ticket ticket, SetReadKind kind, string context, byte[] data, byte[][] branches = null) {
                Ticket = ticket;
                Kind = kind;
                Context = context;
                if (kind == SetReadKind.Single) {
                    if (data == null || data.Length > ticket.Actor.Codec.Limit) throw new InvalidDataException("Invalid remote length.");
                    Value = ticket.Actor.Codec.Open(data);
                    Head = new SetHead(Value.Version, SetHead.Hash(data));
                } else if (data != null) throw new InvalidDataException("Unexpected remote payload.");
                if (branches != null) {
                    if (kind != SetReadKind.NativeConflict || branches.Length < 2 || branches.Length > 32)
                        throw new InvalidDataException("Invalid conflict snapshot.");
                    long total = 0;
                    foreach (var branch in branches) {
                        if (branch == null || branch.Length == 0 || (total += branch.Length) > ticket.Actor.Codec.Limit)
                            throw new InvalidDataException("Conflict snapshot exceeds the aggregate envelope budget.");
                    }
                    Branches = Array.ConvertAll(branches, branch => new Branch(ticket.Actor, branch));
                }
            }
            internal bool Same(Remote other) => other != null && Kind == other.Kind && Head.Equals(other.Head) && Context == other.Context &&
                (Branches == null ? other.Branches == null : other.Branches != null &&
                Branches.Select(b => b.Digest).SequenceEqual(other.Branches.Select(b => b.Digest)));
        }
        internal sealed class Request {
            internal readonly string Owner;
            internal readonly SetHead Expected, Payload;
            internal readonly string Context;
            internal readonly Guid Attempt;
            internal readonly SetReadKind ExpectedKind;
            private readonly string[] branchDigests;
            internal string[] BranchDigests => branchDigests == null ? null : (string[])branchDigests.Clone();
            private readonly byte[] bytes;
            internal byte[] Bytes => (byte[])bytes.Clone();
            internal Request(Remote expected, SetCloudBook pending, byte[] upload) {
                Owner = pending.Owner;
                Expected = expected.Head;
                ExpectedKind = expected.Kind;
                branchDigests = expected.Branches?.Select(b => b.Digest).ToArray();
                Context = expected.Context;
                Payload = pending.Pending;
                Attempt = pending.Attempt;
                bytes = (byte[])upload.Clone();
            }
        }

        internal sealed class Decision {
            internal readonly SetSyncStep Step;
            internal readonly SaveSet Local;
            internal readonly Remote Seen;
            internal readonly SetCloudBook Book;
            internal readonly SaveSet Replacement;
            internal readonly Request Upload;
            internal readonly Actor Grant;
            internal Task<SaveSetWriter.Outcome> Written;
            internal bool Attempted;
            internal Exception DispatchError;
            internal Decision(SetSyncStep step, SaveSet local = null, Remote seen = null, SetCloudBook book = null,
                SaveSet replacement = null, Request upload = null, Actor grant = null) {
                Step = step;
                Local = local;
                Seen = seen;
                Book = book;
                Replacement = replacement;
                Upload = upload;
                Grant = grant;
            }
        }

        private readonly SaveSetCatalog catalog;
        private Actor current;
        internal SaveSetOwner OwnerLoop;
        private Ticket latest;
        private Remote admitted;
        internal SetCloudSync(SaveSetCatalog catalog) {
            this.catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
            catalog.Freeze();
        }
        // Use a new actor for every authentication/session generation, even the same account.
        internal void ReplaceActor(Actor actor) {
            if (actor != null && (actor.Closed || actor.Claimed)) throw new InvalidOperationException("A new session is required.");
            if (actor != null) actor.Claimed = true;
            current = actor;
            latest = null;
            admitted = null;
        }
        internal void ReleaseActor(Actor actor) { if (current == actor) ReplaceActor(null); }
        private bool Live(Actor actor) => catalog.Current && actor != null && actor == current && !actor.Closed;
        internal bool OwnsDecision(Decision decision) =>
            decision != null && Live(decision.Grant ?? decision.Seen?.Ticket.Actor);
        internal Ticket BeginRead() {
            if (!Live(current)) throw new InvalidOperationException("No current actor.");
            admitted = null;
            return latest = new Ticket(current);
        }
        // The host performs the provider read, respecting the declared total envelope budget.
        // An empty cache enumeration and unavailable provenance both map to Unknown.
        internal Task<Remote> FinishReadAsync(Ticket ticket, SetReadKind kind, string context, byte[] data = null) =>
            FinishBranchesAsync(ticket, kind, context, data, null);
        internal async Task<Remote> FinishBranchesAsync(Ticket ticket, SetReadKind kind, string context, byte[] data, byte[][] branches) {
            if (ticket == null || ticket != latest || !Live(ticket.Actor) || ticket.Consumed) return null;
            ticket.Consumed = true;
            if (kind != SetReadKind.Single && kind != SetReadKind.ConfirmedAbsent &&
                kind != SetReadKind.NativeConflict && kind != SetReadKind.Unknown) return null;
            if (kind != SetReadKind.Unknown && string.IsNullOrWhiteSpace(context)) return null;
            if (data != null && data.Length > ticket.Actor.Codec.Limit) throw new InvalidDataException("Invalid remote length.");
            // Own the provider buffer before returning control, then authenticate on a worker.
            var owned = data == null ? null : (byte[])data.Clone();
            // Clone each provider-owned buffer before crossing a worker boundary.
            if (branches != null) {
                if (branches.Length < 2 || branches.Length > 32) throw new InvalidDataException("Invalid conflict count.");
                long total = 0;
                foreach (var branch in branches)
                    if (branch == null || branch.Length == 0 || (total += branch.Length) > ticket.Actor.Codec.Limit)
                        throw new InvalidDataException("Invalid conflict length.");
            }
            var copies = branches == null ? null : Array.ConvertAll(branches, b => (byte[])b.Clone());
            var result = owned == null && kind != SetReadKind.Single && copies == null ? new Remote(ticket, kind, context, null) :
                await SaveSetOwner.Track(OwnerLoop, Task.Run(() => new Remote(ticket, kind, context, owned, copies)));
            if (ticket != latest || !Live(ticket.Actor)) return null;
            return admitted = result;
        }
        private bool Fresh(Remote read) => read != null && read == admitted && read.Ticket == latest && Live(read.Ticket.Actor);
        internal bool OwnsRecovery(Remote read) => Fresh(read);
        private static Decision Stop(SetSyncStep reason) => new Decision(reason);
        private static bool Complete(SaveSet a, SaveSet b) =>
            a.Revision == b.Revision && a.Parts.Count == b.Parts.Count &&
            a.Parts.All(kv => b.Parts.TryGetValue(kv.Key, out var other) && kv.Value.Schema == other.Schema &&
                kv.Value.Capture().SequenceEqual(other.Capture()));

        // Links this device's save to the signed-in account. A save that followed another account starts without
        // a known cloud version, so a save already in the new account is offered to the player, never overwritten.
        internal Decision Bind(Actor authorized, SaveSet local) {
            if (!Live(authorized)) return Stop(SetSyncStep.Stale);
            var book = SetCloudBook.Bind(current.Owner);
            return new Decision(SetSyncStep.Bind, local, null, book, grant: authorized);
        }

        // Still the untouched defaults of a new install: nothing here is worth keeping or uploading.
        internal static bool Pristine(SaveSet local) => local.Revision == 1;

        internal async Task<Decision> PlanAsync(SaveSet local, Remote remote) {
            if (!Fresh(remote)) return Stop(SetSyncStep.Stale);
            if (!LocalReceiptBook.HasCloud(local.Book)) return Stop(SetSyncStep.Foreign);
            var book = SetCloudBook.Read(local.Book);
            if (book.Owner != current.Owner) return Stop(SetSyncStep.Foreign);
            if (remote.Kind == SetReadKind.Unknown) return Stop(SetSyncStep.Retry);
            if (remote.Kind == SetReadKind.NativeConflict) {
                if (remote.Branches == null || !(current.Provider is IConditionalSetBranchProvider)) return Stop(SetSyncStep.Unsupported);
                if (!book.Pending.Empty) return Stop(SetSyncStep.Uncertain);
                return new Decision(SetSyncStep.Conflict, local, remote, book);
            }
            // Authoritative reads can download or settle an exact pending head
            // independently of conditional write capability.
            if (!book.Pending.Empty) {
                if (remote.Head.Equals(book.Pending)) {
                    if (book.PendingLocal == Guid.Empty) return new Decision(SetSyncStep.Acknowledge, local, remote, book.Accept(remote.Head));
                    if (book.PendingLocal == local.Version) return Download(local, remote, book);
                    // The game saved again before the chosen cloud save arrived. That progress does not build on
                    // the choice: forget the known cloud version, so the next plan asks instead of overwriting it.
                    return new Decision(SetSyncStep.Rejected, local, remote, SetCloudBook.Bind(book.Owner));
                }
                // The old head or a missing remote is not proof that a delayed write was rejected.
                return Stop(SetSyncStep.Uncertain);
            }
            if (remote.Kind == SetReadKind.ConfirmedAbsent && Pristine(local)) return Stop(SetSyncStep.Ready);
            if (remote.Kind == SetReadKind.Single) {
                if (remote.Head.Id == book.Base.Id && !remote.Head.Equals(book.Base)) return Stop(SetSyncStep.Invalid);
                if (remote.Head.Id == local.Version) {
                    var same = await Task.Run(() => Complete(local, remote.Value));
                    if (!Fresh(remote)) return Stop(SetSyncStep.Stale);
                    if (!same) return Stop(SetSyncStep.Invalid);
                }
                if (remote.Head.Equals(book.Base)) {
                    if (!book.Dirty(local)) return Stop(SetSyncStep.Ready);
                } else {
                    if (remote.Head.Id == local.Version || !book.Dirty(local) || Pristine(local))
                        return Download(local, remote, book);
                    var candidate = catalog.Validate(remote.Value, () => Fresh(remote));
                    if (!Fresh(remote)) return Stop(SetSyncStep.Stale);
                    if (candidate == null) return Stop(SetSyncStep.Invalid);
                    return new Decision(SetSyncStep.Conflict, local, remote, book);
                }
            }
            // Only creating/replacing a remote head requires conditional writes.
            if (current.Provider == null) return Stop(SetSyncStep.Unsupported);
            try { current.Codec.Size(local); }
            catch (SaveBudgetExceededException) { return Stop(SetSyncStep.TooLarge); }
            var codec = current.Codec;
            var plan = await Task.Run(() => {
                var wire = codec.Seal(local);
                var pending = book.Prepare(new SetHead(local.Version, SetHead.Hash(wire)));
                return new Decision(SetSyncStep.Upload, local, remote, pending, upload: new Request(remote, pending, wire));
            });
            return Fresh(remote) ? plan : Stop(SetSyncStep.Stale);
        }
        private Decision Download(SaveSet local, Remote remote, SetCloudBook book) {
            var full = catalog.Validate(remote.Value, () => Fresh(remote));
            if (!Fresh(remote)) return Stop(SetSyncStep.Stale);
            if (full == null || !local.Parts.Keys.All(full.Parts.ContainsKey)) return Stop(SetSyncStep.Invalid);
            var receipt = book.Accept(remote.Head);
            // Newly authored defaults or schema upgrades change the content identity, so
            // the applied image stays dirty against the original authenticated head.
            if (full.Version == local.Version)
                return new Decision(SetSyncStep.Acknowledge, local, remote, receipt);
            return new Decision(SetSyncStep.Download, local, remote, receipt, full.WithBook(LocalReceiptBook.WithCloud(local.Book, receipt.Encode())));
        }

        // Validate each complete candidate on the owner context; schema callbacks are
        // never run by transport workers. A failed candidate stays visible, unavailable.
        internal string[] ConflictIssues(Remote read) {
            if (!Fresh(read) || read.Branches == null) return null;
            var issues = new string[read.Branches.Length];
            for (var i = 0; i < issues.Length; ++i) {
                var branch = read.Branches[i];
                issues[i] = branch.Issue;
                if (issues[i] == null && catalog.Validate(branch.Value, () => Fresh(read)) == null)
                    issues[i] = "The complete candidate does not satisfy the current catalog.";
                if (!Fresh(read)) return null;
            }
            return issues;
        }
        internal async Task<Decision> ResolveBranchesAsync(Decision conflict, SaveSet local, Remote fresh, SetChoice choice, int selected) {
            if (conflict?.Step != SetSyncStep.Conflict || conflict.Local != local || !Fresh(fresh) ||
                conflict.Seen == fresh || conflict.Seen.Ticket.Actor != current || !conflict.Seen.Same(fresh))
                return Stop(SetSyncStep.Stale);
            if (fresh.Branches == null || !(current.Provider is IConditionalSetBranchProvider)) return Stop(SetSyncStep.Unsupported);
            if (choice == SetChoice.Defer) return Stop(SetSyncStep.Deferred);
            byte[] upload;
            if (choice == SetChoice.KeepLocal) {
                var codec = current.Codec;
                try { codec.Size(local); }
                catch (SaveBudgetExceededException) { return Stop(SetSyncStep.TooLarge); }
                upload = await Task.Run(() => codec.Seal(local));
            } else if (choice == SetChoice.TakeRemote) {
                if (selected < 0 || selected >= fresh.Branches.Length) return Stop(SetSyncStep.Invalid);
                var branch = fresh.Branches[selected];
                if (branch.Value == null || catalog.Validate(branch.Value, () => Fresh(fresh)) == null ||
                    !local.Parts.Keys.All(branch.Value.Parts.ContainsKey)) return Stop(SetSyncStep.Invalid);
                if (branch.Value.Version == local.Version) {
                    var equal = await Task.Run(() => Complete(local, branch.Value));
                    if (!Fresh(fresh)) return Stop(SetSyncStep.Stale);
                    if (!equal) return Stop(SetSyncStep.Invalid);
                }
                upload = branch.Bytes;
            } else return Stop(SetSyncStep.Invalid);
            if (!Fresh(fresh)) return Stop(SetSyncStep.Stale);
            // Only the pending receipt is persisted now. The chosen remote set is not
            // imported until an independent read proves the new authoritative head.
            var version = choice == SetChoice.KeepLocal ? local.Version : fresh.Branches[selected].Value.Version;
            var payload = new SetHead(version, SetHead.Hash(upload));
            var pending = choice == SetChoice.TakeRemote ? conflict.Book.PrepareImport(payload, local.Version) : conflict.Book.Prepare(payload);
            return new Decision(SetSyncStep.Upload, local, fresh, pending, upload: new Request(fresh, pending, upload));
        }

        // Resolve only a fresh read of the original conflict. A local choice authorizes a
        // durable rebase first. A subsequent read and conditional write are still required.
        internal Decision Resolve(Decision conflict, SaveSet local, Remote fresh, SetChoice choice,
            Func<SaveSet, SaveSet, IEnumerable<SavePart>> merge = null) {
            if (conflict?.Step != SetSyncStep.Conflict || conflict.Local != local || !Fresh(fresh) ||
                conflict.Seen == fresh || conflict.Seen.Ticket.Actor != current || !conflict.Seen.Same(fresh))
                return Stop(SetSyncStep.Stale);
            if (choice == SetChoice.Defer) return Stop(SetSyncStep.Deferred);
            if (choice == SetChoice.TakeRemote) return Download(local, fresh, conflict.Book);
            // KeepLocal/merge must not durably rebase a read-only session.
            if (current.Provider == null) return Stop(SetSyncStep.Unsupported);
            var remote = catalog.Validate(fresh.Value, () => Fresh(fresh));
            if (!Fresh(fresh)) return Stop(SetSyncStep.Stale);
            if (remote == null) return Stop(SetSyncStep.Invalid);
            var basis = conflict.Book.Rebase(fresh.Head);
            if (choice == SetChoice.KeepLocal) return new Decision(SetSyncStep.Rebase, local, fresh, basis);
            if (choice != SetChoice.Merge || merge == null) return Stop(SetSyncStep.Invalid);
            // Hand the merge contract payloads only. Do not expose account receipts as game data.
            var parts = merge(local.WithBook(Array.Empty<byte>()), remote);
            if (!Fresh(fresh)) return Stop(SetSyncStep.Stale);
            if (parts == null) return Stop(SetSyncStep.Deferred);
            // An application iterator can change identity on acquisition, MoveNext,
            // Current or Dispose. Stop before resuming a stale application callback.
            var captured = new List<SavePart>();
            using (var iterator = parts.GetEnumerator()) {
                while (Fresh(fresh) && iterator.MoveNext()) {
                    if (!Fresh(fresh)) return Stop(SetSyncStep.Stale);
                    captured.Add(iterator.Current);
                    if (captured.Count > local.Parts.Count + remote.Parts.Count) return Stop(SetSyncStep.Invalid);
                }
            }
            if (!Fresh(fresh)) return Stop(SetSyncStep.Stale);
            var combined = new SaveSet(Guid.NewGuid(), checked(local.Revision + 1), captured, LocalReceiptBook.WithCloud(local.Book, basis.Encode()));
            if (!local.Parts.Keys.All(combined.Parts.ContainsKey) || !remote.Parts.Keys.All(combined.Parts.ContainsKey))
                return Stop(SetSyncStep.Invalid);
            var valid = catalog.Validate(combined, () => Fresh(fresh));
            if (!Fresh(fresh)) return Stop(SetSyncStep.Stale);
            if (!ReferenceEquals(valid, combined)) return Stop(SetSyncStep.Invalid);
            return new Decision(SetSyncStep.Merge, local, fresh, basis, combined);
        }

        // The coordinator must use the SAME writer as the typed save path and publish its
        // outcome in FIFO order. No worker touches game contracts or identity generation.
        internal Task<SaveSetWriter.Outcome> Persist(Decision plan, SaveSetWriter writer) {
            if (plan == null || writer == null || plan.Written != null || plan.Book == null ||
                !Live(current) || plan.Book.Owner != current.Owner ||
                (plan.Step == SetSyncStep.Bind ? plan.Grant != current : !Fresh(plan.Seen)) ||
                !(plan.Step is SetSyncStep.Bind or SetSyncStep.Upload or SetSyncStep.Acknowledge or SetSyncStep.Download
                    or SetSyncStep.Rebase or SetSyncStep.Merge or SetSyncStep.Rejected or SetSyncStep.Reconciled))
                throw new InvalidOperationException("Expired or non-mutating cloud decision.");
            return plan.Written = plan.Replacement == null
                ? writer.Book(plan.Local, LocalReceiptBook.WithCloud(plan.Local.Book, plan.Book.Encode()))
                : writer.Replace(plan.Local, plan.Replacement);
        }

        // An IO exception or SDK acceptance does not settle a pending commit. Even an
        // apparent success is reconciled against a new authenticated single-head read.
        internal async Task<SetSyncStep> DispatchAsync(Decision plan, SaveSet local, Remote fresh) {
            if (plan?.Step != SetSyncStep.Upload || plan.Written == null || !plan.Written.IsCompletedSuccessfully ||
                plan.Written.Result.Code != DataCode.CommittedLocal || plan.Attempted ||
                !Fresh(fresh) || plan.Seen.Ticket.Actor != current ||
                plan.Written.Result.Value != local || !plan.Seen.Same(fresh)) return SetSyncStep.Stale;
            var actor = current;
            plan.Attempted = true;
            admitted = null;
            SetReply reply;
            try {
                if (plan.Upload.ExpectedKind == SetReadKind.NativeConflict) {
                    if (!(actor.Provider is IConditionalSetBranchProvider branches)) return SetSyncStep.Stale;
                    reply = await branches.CompareBranchesAndWriteAsync(plan.Upload);
                } else reply = await actor.Provider.CompareAndWriteAsync(plan.Upload);
            }
            catch (Exception error) when (!(error is OutOfMemoryException)) { plan.DispatchError = error; return Live(actor) ? SetSyncStep.Uncertain : SetSyncStep.Stale; }
            if (!Live(actor)) return SetSyncStep.Stale;
            return reply == SetReply.TerminalNotApplied ? SetSyncStep.Rejected : SetSyncStep.Uncertain;
        }

        // No timer, repeat invocation, local cache miss or canceled waiter can clear pending.
        // After a restart a provider must be able to fence the exact durable operation ID.
        internal async Task<Decision> ResolveRejectionAsync(SaveSet local, Remote fresh) {
            if (!Fresh(fresh)) return Stop(SetSyncStep.Stale);
            var actor = current;
            if (!LocalReceiptBook.HasCloud(local.Book)) return Stop(SetSyncStep.Foreign);
            var book = SetCloudBook.Read(local.Book);
            if (book.Owner != actor.Owner) return Stop(SetSyncStep.Foreign);
            if (book.Pending.Empty || book.Pending.Equals(fresh.Head) ||
                (fresh.Kind == SetReadKind.Unknown || (fresh.Kind == SetReadKind.NativeConflict && fresh.Branches == null))) return Stop(SetSyncStep.Uncertain);
            if (actor.Provider == null) return Stop(SetSyncStep.Uncertain);
            if (actor.Provider is ISetAppliedReadback history) {
                byte[] bytes;
                try { bytes = await history.ReadAppliedAsync(book.Owner, book.Attempt, book.Pending, actor.Codec.Limit); }
                catch (Exception error) when (!(error is OutOfMemoryException)) {
                    return Stop(Fresh(fresh) ? SetSyncStep.Uncertain : SetSyncStep.Stale);
                }
                if (!Fresh(fresh)) return Stop(SetSyncStep.Stale);
                if (bytes != null) {
                    // Capture before crossing threads. The writer will also compare
                    // the exact local snapshot, preventing queued/newer edits being lost.
                    if (bytes.Length == 0 || bytes.Length > actor.Codec.Limit) return Stop(SetSyncStep.Invalid);
                    var owned = (byte[])bytes.Clone();
                    bool exact;
                    try {
                        exact = await SaveSetOwner.Track(OwnerLoop, Task.Run(() => {
                            if (SetHead.Hash(owned) != book.Pending.Digest) return false;
                            var applied = actor.Codec.Open(owned);
                            return applied.Version == book.Pending.Id &&
                                (local.Version != applied.Version || Complete(local, applied));
                        }));
                    } catch (Exception error) when (!(error is OutOfMemoryException)) {
                        return Stop(Fresh(fresh) ? SetSyncStep.Invalid : SetSyncStep.Stale);
                    }
                    if (!Fresh(fresh)) return Stop(SetSyncStep.Stale);
                    if (!exact) return Stop(SetSyncStep.Invalid);
                    // This is ONLY a durable receipt for P. Q remains the current
                    // observation; no data import, rebase to Q or repeated dispatch.
                    return new Decision(SetSyncStep.Reconciled, local, fresh, book.Accept(book.Pending));
                }
            }
            bool rejected;
            try { rejected = await actor.Provider.PermanentlyRejectedAsync(book.Owner, book.Attempt, book.Pending); }
            catch (Exception) { return Stop(SetSyncStep.Uncertain); }
            if (!Fresh(fresh)) return Stop(SetSyncStep.Stale);
            return rejected ? new Decision(SetSyncStep.Rejected, local, fresh, book.ClearRejected()) : Stop(SetSyncStep.Uncertain);
        }
    }
}