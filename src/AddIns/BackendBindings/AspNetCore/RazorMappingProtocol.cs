using System;
using System.Collections.Generic;
using System.Text.Json;

namespace ICSharpCode.AspNetCore;

public sealed record RazorMappingRequest(
	string Workspace,
	string Document,
	long Version,
	string TextChecksum,
	string Operation,
	RazorLspPosition? Position = null,
	RazorLspRange? Range = null,
	JsonElement? Payload = null);

public sealed record RazorMappingResponse(
	string Document,
	long Version,
	bool Verified,
	IReadOnlyList<RazorMappingDiagnostic> Diagnostics,
	IReadOnlyList<RazorMappingLocation> Locations,
	IReadOnlyList<RazorMappingTextEdit> Edits,
	string Error = null);

public sealed record RazorMappingDiagnostic(RazorLspRange Range, string Message, int Severity = 1);
public sealed record RazorMappingLocation(string Uri, RazorLspRange Range);
public sealed record RazorMappingTextEdit(RazorLspRange Range, string NewText);

public static class RazorMappingProtocol
{
	public const string ProtocolVersion = "1";
	public const string MapPositionMethod = "razor/mapPosition";
	public const string MapRangeMethod = "razor/mapRange";
	public const string GetDiagnosticsMethod = "razor/getDiagnostics";
	public const string ApplyEditMethod = "razor/applyEdit";

	public const string StaleSnapshotError = "staleSnapshot";
	public const string UnmappablePositionError = "unmappablePosition";

	public static bool IsCurrent(RazorMappingRequest request, string document, long version, string checksum)
		=> request != null && string.Equals(request.Document, document, StringComparison.Ordinal)
			&& request.Version == version && string.Equals(request.TextChecksum, checksum, StringComparison.Ordinal);

	public static JsonElement Serialize<T>(T value) => JsonSerializer.SerializeToElement(value);
}
