# Catalog and codecs

For game integrators: key with durable GUID; symbol is just a code name. Apply typed factory and preservation; The runtime does not look up the type using reflection to register. Newtonsoft implements JSON serialization according to its contract; Private codec settings do not inherit the game's JsonConvert.DefaultSettings.

For model owners: schema/migration/validation/importer belongs to the game. Load decodes again from committed bytes so as not to share the mutable model with the cache. Migration does not write files and does not give rewards. Consumer slot attribute is generator input; Data does not reference consumers.
