namespace CoinCreatorsWebsite.Services.Recipe;

/// <summary>The severity of a recipe validation issue (mirrors the engine's DiagnosticSeverity).</summary>
public enum RecipeIssueSeverity
{
    Info,
    Warning,
    Error,
}

/// <summary>One validation issue. <see cref="Code"/> is the field path (e.g. <c>identity.name</c>).</summary>
public sealed record RecipeIssue(string Code, string Message, RecipeIssueSeverity Severity);

/// <summary>The outcome of validating an assembled recipe against the real build engine.</summary>
public sealed record RecipeValidationResult(bool IsValid, IReadOnlyList<RecipeIssue> Issues)
{
    public static RecipeValidationResult Valid { get; } = new(true, Array.Empty<RecipeIssue>());

    /// <summary>The Error-severity issues only (the ones that block a build).</summary>
    public IEnumerable<RecipeIssue> Errors => Issues.Where(i => i.Severity == RecipeIssueSeverity.Error);
}

/// <summary>
/// Validates an assembled recipe JSON document using the real CoinCreators foundry engine, so the
/// website only ever emits recipes the actual build pipeline will accept.
/// </summary>
public interface IRecipeValidationService
{
    /// <summary>
    /// Parses and validates the recipe. When the engine library is present it runs the real
    /// loader + validator; otherwise it is a no-op that returns a valid result so the site still
    /// works standalone.
    /// </summary>
    RecipeValidationResult Validate(string recipeJson);
}
