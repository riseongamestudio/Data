﻿using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
namespace RiseOn.Data.Cloud.Generator {
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    public sealed class CloudAnalyzer : DiagnosticAnalyzer {
        private static readonly DiagnosticDescriptor rule = new("RODC001", "Use RiseOn Data for saved games", "Use DataSdk.Load/SaveAsync/FlushAsync, Data.Cloud settings and an optional conflict view prefab. Call DataCloudSdk.SyncAsync only at a safe checkpoint instead of {0}", "RiseOn.Data.Cloud", DiagnosticSeverity.Warning, true);
        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(rule);
        public override void Initialize(AnalysisContext context) {
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None); context.EnableConcurrentExecution();
            context.RegisterCompilationStartAction(start => {
                if (start.Compilation.AssemblyName is "RiseOn.Data.Cloud" or "RiseOn.Data.Cloud.Editor" or "RiseOn.Data.Cloud.GameKit.Editor" or "Google.Play.Games" or "Apple.GameKit") return;
                if (!start.Compilation.ReferencedAssemblyNames.Any(value => value.Name is "RiseOn.Data.Cloud")) return;
                start.RegisterOperationAction(Check, OperationKind.Invocation, OperationKind.MethodReference, OperationKind.PropertyReference, OperationKind.EventReference);
            });
        }
        private static void Check(OperationAnalysisContext context) {
            var member = context.Operation switch { IInvocationOperation value => (ISymbol)value.TargetMethod, IMethodReferenceOperation value => value.Method, IPropertyReferenceOperation value => value.Property, IEventReferenceOperation value => value.Event, _ => null };
            if (member == null) return;
            var type = member.ContainingType?.ToDisplayString(); var assembly = member.ContainingAssembly?.Name;
            var wrapped = assembly is "Google.Play.Games" && (member.ContainingNamespace?.ToDisplayString().StartsWith("GooglePlayGames.BasicApi.SavedGame", System.StringComparison.Ordinal) is true || type is "GooglePlayGames.PlayGamesPlatform" && member.Name is "SavedGame");
            wrapped |= assembly is "Apple.GameKit" && (type is "Apple.GameKit.GKSavedGame" || type is "Apple.GameKit.GKLocalPlayer" && member.Name is "FetchSavedGames" or "SaveGameData" or "ResolveConflictingSavedGames" or "SavedGameModified" or "HasConflictingSavedGames");
            if (wrapped) context.ReportDiagnostic(Diagnostic.Create(rule, context.Operation.Syntax.GetLocation(), member.ToDisplayString()));
        }
    }
}