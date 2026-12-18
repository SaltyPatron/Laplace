using System.Text.Json.Serialization;

namespace Laplace.Endpoints.OpenAICompat;

internal sealed record EstateRecipeSummary(
    string Name,
    string FileName,
    string RelativePath,
    string Grammar,
    string Format,
    string Like,
    IReadOnlyList<string> Matches);

internal sealed record EstateSourceEntry(
    int Order,
    string Name,
    IReadOnlyList<string> Aliases,
    string Witness,
    string Called,
    string? WitnessId,
    string Lineage,
    string TrustClass,
    string Held,
    IReadOnlyList<string> Roots,
    IReadOnlyList<string> Files,
    IReadOnlyList<string> After,
    IReadOnlyList<string> Reads,
    double? Room,
    bool StagedOnDisk,
    string StageStatus,
    string? MatchedPath,
    IReadOnlyList<EstateRecipeSummary> Recipes,
    string? DataSet = null,
    bool Fetchable = false,
    string? FetchKind = null,
    string Category = "",
    bool Foundation = false,
    [property: JsonPropertyName("opt_in")] bool OptIn = false);

internal sealed record EstateReport(
    [property: JsonPropertyName("object")] string Object,
    [property: JsonPropertyName("host")] string Host,
    [property: JsonPropertyName("cli_available")] bool CliAvailable,
    [property: JsonPropertyName("cli_path")] string? CliPath,
    [property: JsonPropertyName("recipes_dir")] string? RecipesDir,
    [property: JsonPropertyName("grammars_dir")] string? GrammarsDir,
    [property: JsonPropertyName("data_dir")] string? DataDir,
    [property: JsonPropertyName("compiled_grammars")] IReadOnlyList<string> CompiledGrammars,
    [property: JsonPropertyName("native_grammars")] IReadOnlyList<string> NativeGrammars,
    [property: JsonPropertyName("sources")] IReadOnlyList<EstateSourceEntry> Sources);

internal sealed record StudioRecipeCatalogItem(
    string Name,
    string? Source,
    [property: JsonPropertyName("relative_path")] string RelativePath,
    string Grammar,
    string Format,
    string Like,
    IReadOnlyList<string> Matches,
    string Content);

internal sealed record RecipeStudioCatalog(
    [property: JsonPropertyName("object")] string Object,
    [property: JsonPropertyName("cli_available")] bool CliAvailable,
    [property: JsonPropertyName("recipes_dir")] string? RecipesDir,
    [property: JsonPropertyName("grammars_dir")] string? GrammarsDir,
    [property: JsonPropertyName("compiled_grammars")] IReadOnlyList<string> CompiledGrammars,
    [property: JsonPropertyName("native_grammars")] IReadOnlyList<string> NativeGrammars,
    [property: JsonPropertyName("formats")] IReadOnlyList<string> Formats,
    [property: JsonPropertyName("trust_classes")] IReadOnlyList<string> TrustClasses,
    [property: JsonPropertyName("recipes")] IReadOnlyList<StudioRecipeCatalogItem> Recipes);

internal sealed record RecipeLintSummary(
    string? Name,
    IReadOnlyList<string> Matches,
    string? Grammar,
    string? Format,
    string? Like,
    [property: JsonPropertyName("trust_class")] string? TrustClass,
    [property: JsonPropertyName("has_layout")] bool HasLayout,
    [property: JsonPropertyName("has_content")] bool HasContent,
    [property: JsonPropertyName("has_thing")] bool HasThing,
    [property: JsonPropertyName("has_attest")] bool HasAttest,
    [property: JsonPropertyName("directive_count")] int DirectiveCount);

internal sealed record RecipeLintResult(
    bool Valid,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> Warnings,
    RecipeLintSummary Summary);

internal sealed record StudioCliResult(
    bool Ok,
    [property: JsonPropertyName("exit_code")] int? ExitCode,
    [property: JsonPropertyName("timed_out")] bool TimedOut,
    [property: JsonPropertyName("elapsed_ms")] double ElapsedMs,
    string Cli,
    IReadOnlyList<string> Arguments,
    string Stdout,
    string Stderr,
    [property: JsonPropertyName("output_incomplete")] bool OutputIncomplete);

internal sealed record InspectRecordPreview(
    [property: JsonPropertyName("record_index")] int RecordIndex,
    IReadOnlyList<string> Held,
    IReadOnlyList<string> Claims);

internal sealed record RecipeInspectResult(
    [property: JsonPropertyName("object")] string Object,
    string Filename,
    RecipeLintResult Lint,
    bool Executed,
    bool Ok,
    [property: JsonPropertyName("exit_code")] int? ExitCode,
    [property: JsonPropertyName("timed_out")] bool TimedOut,
    [property: JsonPropertyName("elapsed_ms")] double ElapsedMs,
    [property: JsonPropertyName("records_count")] int RecordsCount,
    [property: JsonPropertyName("claims_count")] int ClaimsCount,
    [property: JsonPropertyName("unresolved_obligations_count")] long? UnresolvedObligationsCount,
    [property: JsonPropertyName("compositions_count")] long? CompositionsCount,
    IReadOnlyList<InspectRecordPreview> Records,
    IReadOnlyList<string> Claims,
    IReadOnlyList<string> Obligations,
    string Stdout,
    string Stderr);

internal sealed record RecipeDraftResult(
    [property: JsonPropertyName("object")] string Object,
    string Filename,
    [property: JsonPropertyName("recipe_dsl")] string RecipeDsl,
    string? Grammar,
    string? Format,
    RecipeLintResult Lint);

internal sealed record RecipeAdmitResult(
    [property: JsonPropertyName("object")] string Object,
    string Filename,
    string Source,
    string Witness,
    [property: JsonPropertyName("trust_class")] string TrustClass,
    RecipeLintResult Lint,
    bool Executed,
    bool Ok,
    [property: JsonPropertyName("exit_code")] int? ExitCode,
    [property: JsonPropertyName("timed_out")] bool TimedOut,
    [property: JsonPropertyName("elapsed_ms")] double ElapsedMs,
    string Stdout,
    string Stderr);
