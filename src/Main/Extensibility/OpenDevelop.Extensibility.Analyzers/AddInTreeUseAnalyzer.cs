using System.Collections.Generic;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace OpenDevelop.Extensibility.Analyzers
{
	/// <summary>
	/// ODEXT100: a Keystone extension part (a type deriving from OpenDevelop.Extensibility's Extension or ExtensionPart)
	/// uses AddInTree's static services (ICSharpCode.SharpDevelop.SD). Those exist only in the IDE process, on the UI
	/// machine, so the part cannot run out of process or, later, beside a remote workspace. The message names the
	/// Keystone area that replaces the service (doc/technotes/keystone-remoting.md).
	/// </summary>
	[DiagnosticAnalyzer(LanguageNames.CSharp)]
	public sealed class AddInTreeUseAnalyzer : DiagnosticAnalyzer
	{
		public const string DiagnosticId = "ODEXT100";

		static readonly DiagnosticDescriptor Rule = new DiagnosticDescriptor(
			DiagnosticId,
			"Keystone extension part uses the AddInTree API",
			"'{0}' uses SD.{1}, AddInTree's IDE-process API; use {2}",
			"OpenDevelop.Extensibility",
			DiagnosticSeverity.Warning,
			isEnabledByDefault: true,
			description: "Extension parts reach the IDE only through OpenDevelop.Extensibility, so they can run out of process and beside a remote workspace. A missing Keystone API is added to Keystone, not worked around with SD.",
			helpLinkUri: "https://opendevelop.net/extensibility/concepts#experimental-api");

		/// <summary>The Keystone replacement for each SD member; others get the general advice.</summary>
		static readonly Dictionary<string, string> Replacements = new Dictionary<string, string> {
			["MessageService"] = "Extensibility.Shell().ShowPromptAsync",
			["FileService"] = "Extensibility.Documents() and Shell().ShowOpenFileDialogAsync",
			["Workbench"] = "Extensibility.Documents() or Shell() (tool windows, dialogs)",
			["ProjectService"] = "Extensibility.Workspaces()",
			["ResourceService"] = "a \"%Key%\" string, localized by the host",
			["PropertyService"] = "Extensibility.Settings()",
			["MainThread"] = "the async Keystone API, with Remote UI for UI",
			["StatusBar"] = "Extensibility.Shell().StartProgressReportingAsync",
			["BuildService"] = "Extensibility.Workspaces().BuildAsync",
			["Debugger"] = "Extensibility.Workspaces() launch APIs",
			["OutputPad"] = "Extensibility.Views().Output",
		};

		public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Rule);

		public override void Initialize(AnalysisContext context)
		{
			context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
			context.EnableConcurrentExecution();
			context.RegisterCompilationStartAction(start => {
				INamedTypeSymbol? sd = start.Compilation.GetTypeByMetadataName("ICSharpCode.SharpDevelop.SD");
				INamedTypeSymbol? extension = start.Compilation.GetTypeByMetadataName("OpenDevelop.Extensibility.Extension");
				INamedTypeSymbol? part = start.Compilation.GetTypeByMetadataName("OpenDevelop.Extensibility.ExtensionPart");
				if (sd == null || (extension == null && part == null))
					return;
				start.RegisterOperationAction(c => Check(c, sd, extension, part),
					OperationKind.PropertyReference, OperationKind.Invocation, OperationKind.FieldReference, OperationKind.MethodReference);
			});
		}

		static void Check(OperationAnalysisContext context, INamedTypeSymbol sd, INamedTypeSymbol? extension, INamedTypeSymbol? part)
		{
			ISymbol? member = context.Operation switch {
				IPropertyReferenceOperation p => p.Property,
				IInvocationOperation i => i.TargetMethod,
				IFieldReferenceOperation f => f.Field,
				IMethodReferenceOperation m => m.Method,
				_ => null,
			};
			if (member == null || !SymbolEqualityComparer.Default.Equals(member.ContainingType?.OriginalDefinition, sd))
				return;
			INamedTypeSymbol? owner = context.ContainingSymbol.ContainingType;
			for (INamedTypeSymbol? t = owner; t != null; t = t.ContainingType) {
				if (DerivesFrom(t, extension) || DerivesFrom(t, part)) {
					string name = member is IMethodSymbol method ? method.OriginalDefinition.Name : member.Name;
					string replacement = Replacements.TryGetValue(name, out string? r) ? r : "the OpenDevelop.Extensibility area that covers it, or add one to Keystone";
					context.ReportDiagnostic(Diagnostic.Create(Rule, context.Operation.Syntax.GetLocation(), t.Name, name, replacement));
					return;
				}
			}
		}

		static bool DerivesFrom(INamedTypeSymbol type, INamedTypeSymbol? baseType)
		{
			if (baseType == null)
				return false;
			for (INamedTypeSymbol? t = type.BaseType; t != null; t = t.BaseType)
				if (SymbolEqualityComparer.Default.Equals(t.OriginalDefinition, baseType))
					return true;
			return false;
		}
	}
}
