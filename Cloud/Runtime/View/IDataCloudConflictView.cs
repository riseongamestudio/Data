﻿using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine.UIElements;
namespace RiseOn.Data.Cloud {
    public enum DataCloudSelection { Defer, KeepLocal, UseCloud }
    public readonly struct DataCloudChoice {
        public DataCloudSelection Selection { get; }
        public int Candidate { get; }
        private DataCloudChoice(DataCloudSelection selection, int candidate) { Selection = selection; Candidate = candidate; }
        public static DataCloudChoice Defer => default;
        public static DataCloudChoice KeepLocal => new(DataCloudSelection.KeepLocal, -1);
        public static DataCloudChoice UseCloud(int candidate) { return new(DataCloudSelection.UseCloud, candidate); }
    }
    public sealed class DataCloudCopy {
        public DateTime? SavedUtc { get; }
        public string DeviceName { get; }
        public bool Available { get; }
        public string Issue { get; }
        internal DataCloudCopy(DateTime? time, string device, bool available, string issue = null) { SavedUtc = time; DeviceName = string.IsNullOrWhiteSpace(device) ? "Không rõ" : device; Available = available; Issue = issue; }
    }
    public sealed class DataCloudConflict {
        public string KeyName { get; }
        public DataCloudCopy Local { get; }
        public IReadOnlyList<DataCloudCopy> Cloud { get; }
        internal DataCloudConflict(string name, DataCloudCopy local, DataCloudCopy[] cloud) { KeyName = name; Local = local; Cloud = Array.AsReadOnly(cloud); }
    }
    public interface IDataCloudConflictView {
        UIDocument Document { get; }
        Task<DataCloudChoice> ChooseAsync(DataCloudConflict conflict, CancellationToken token);
    }
}