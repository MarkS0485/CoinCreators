namespace Foundry.Core.Services.Recipe;

/// <summary>
/// Default <see cref="IRecipeValidationService"/>.
///
/// When the on-disk (or, eventually, NuGet) Forge.Core library is referenced the
/// <c>FORGE_LIB</c> compile constant is defined and this calls the REAL engine:
/// <c>RecipeLoader.Parse</c> then <c>RecipeValidator.Validate</c>. A parse exception (malformed or
/// invalid-shape JSON) becomes a single Error issue carrying the exception message.
///
/// When the library is absent the constant is undefined and validation is a no-op that returns a
/// valid result, so the website still builds and runs standalone.
/// </summary>
public sealed class RecipeValidationService(ILogger<RecipeValidationService> logger) : IRecipeValidationService
{
    public RecipeValidationResult Validate(string recipeJson)
    {
#if FORGE_LIB
        try
        {
            var spec = global::Forge.Core.RecipeLoader.Parse(recipeJson);
            var diagnostics = global::Forge.Core.RecipeValidator.Validate(spec);

            var issues = diagnostics
                .Select(d => new RecipeIssue(d.Code, d.Message, MapSeverity(d.Severity)))
                .ToList();

            bool isValid = !issues.Any(i => i.Severity == RecipeIssueSeverity.Error);
            return new RecipeValidationResult(isValid, issues);
        }
        catch (Exception ex)
        {
            // Malformed/invalid-shape JSON the loader rejects outright. Surface as a single error.
            logger.LogWarning(ex, "Recipe failed to parse before engine validation");
            return new RecipeValidationResult(
                false,
                new[] { new RecipeIssue("recipe", ex.Message, RecipeIssueSeverity.Error) });
        }
#else
        logger.LogDebug("Forge.Core engine validation is unavailable (FORGE_LIB not defined); skipping.");
        _ = recipeJson;
        return RecipeValidationResult.Valid;
#endif
    }

#if FORGE_LIB
    private static RecipeIssueSeverity MapSeverity(global::Forge.Core.DiagnosticSeverity severity) => severity switch
    {
        global::Forge.Core.DiagnosticSeverity.Error => RecipeIssueSeverity.Error,
        global::Forge.Core.DiagnosticSeverity.Warning => RecipeIssueSeverity.Warning,
        _ => RecipeIssueSeverity.Info,
    };
#endif
}
