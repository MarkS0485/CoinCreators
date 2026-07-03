namespace Foundry.Core.Models.Recipe;

/// <summary>
/// The Submit form's optional wallet-icon uploads (paid tier only): one PNG per canonical size. Kept
/// SEPARATE from <see cref="CoinRecipeForm"/> (which is JSON-serialized into <c>RecipeJson</c>, and
/// <see cref="Microsoft.AspNetCore.Http.IFormFile"/> is not serializable). The controller validates each
/// supplied file and stores it via <c>CoinIconStore</c>; none of this is persisted into the recipe.
/// </summary>
public sealed class IconUploadModel
{
    public Microsoft.AspNetCore.Http.IFormFile? Png16 { get; set; }
    public Microsoft.AspNetCore.Http.IFormFile? Png32 { get; set; }
    public Microsoft.AspNetCore.Http.IFormFile? Png64 { get; set; }
    public Microsoft.AspNetCore.Http.IFormFile? Png128 { get; set; }
    public Microsoft.AspNetCore.Http.IFormFile? Png256 { get; set; }

    /// <summary>size -> file, for the sizes the customer actually supplied (ascending).</summary>
    public IEnumerable<(int Size, Microsoft.AspNetCore.Http.IFormFile File)> Provided()
    {
        if (Png16 is not null) yield return (16, Png16);
        if (Png32 is not null) yield return (32, Png32);
        if (Png64 is not null) yield return (64, Png64);
        if (Png128 is not null) yield return (128, Png128);
        if (Png256 is not null) yield return (256, Png256);
    }

    /// <summary>True if the customer supplied at least one icon file.</summary>
    public bool Any => Png16 is not null || Png32 is not null || Png64 is not null
                       || Png128 is not null || Png256 is not null;
}
