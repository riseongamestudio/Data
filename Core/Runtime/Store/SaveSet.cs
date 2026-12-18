﻿using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;

namespace RiseOn.Data {
    // Only immutable captures cross the worker boundary. An unchanged part is reused, never re-serialized.
    internal sealed class SavePart {
        internal Guid Id { get; }
        internal int Schema { get; }
        private readonly byte[] captured;
        internal int Length => captured.Length;
        internal SavePart(Guid id, int schema, byte[] json) {
            if (id == Guid.Empty || schema < 1 || json == null || json.Length == 0)
                throw new InvalidDataException("Invalid save record.");
            Id = id;
            Schema = schema;
            captured = (byte[])json.Clone();
        }
        // A new admission always gets a new token even when a caller resubmits an old capture.
        internal SavePart Fresh() => (SavePart)MemberwiseClone();
        internal byte[] Capture() => (byte[])captured.Clone();
        internal void Write(BinaryWriter writer) => writer.Write(captured);
    }

    internal sealed class SaveSet {
        internal Guid Version { get; }
        internal long Revision { get; }
        internal IReadOnlyDictionary<Guid, SavePart> Parts { get; }
        private readonly byte[] book;
        internal byte[] Book => (byte[])book.Clone();
        internal int BookSize => book.Length;
        internal SaveSet(Guid version, long revision, IEnumerable<SavePart> parts, byte[] localBook) {
            if (version == Guid.Empty || revision < 1 || parts == null || localBook == null)
                throw new InvalidDataException("Invalid save identity.");
            Version = version;
            Revision = revision;
            var copy = new Dictionary<Guid, SavePart>();
            foreach (var part in parts) {
                if (part == null || copy.ContainsKey(part.Id)) throw new InvalidDataException("Duplicate or absent save record.");
                copy.Add(part.Id, part);
            }
            Parts = new ReadOnlyDictionary<Guid, SavePart>(copy);
            book = (byte[])localBook.Clone();
        }
        internal SaveSet WithBook(byte[] localBook) => new SaveSet(Version, Revision, Parts.Values, localBook);
        internal SaveSet Apply(IEnumerable<SavePart> edits, byte[] localBook) {
            var next = new Dictionary<Guid, SavePart>();
            foreach (var item in Parts) next.Add(item.Key, item.Value);
            var seen = new HashSet<Guid>();
            foreach (var part in edits) {
                if (part == null || !seen.Add(part.Id)) throw new InvalidDataException("Invalid batch.");
                next[part.Id] = part.Fresh();
            }
            if (seen.Count == 0) return WithBook(localBook);
            return new SaveSet(Guid.NewGuid(), checked(Revision + 1), next.Values, localBook);
        }
    }
}