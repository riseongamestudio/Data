﻿using System;
namespace RiseOn.Data {
    /// <summary>Declares a consumer-owned slot for the Data generator without a game settings row.</summary>
    [AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
    public sealed class DataSlotAttribute : Attribute {
        public string Id { get; }
        public string Symbol { get; }
        public Type Model { get; }
        public int Schema { get; }
        public DataSlotAttribute(string id, string symbol, Type model, int schema = 1) { Id = id; Symbol = symbol; Model = model; Schema = schema; }
    }
}