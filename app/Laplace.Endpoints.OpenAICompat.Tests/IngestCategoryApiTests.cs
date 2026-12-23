using Laplace.Endpoints.OpenAICompat;
using Xunit;

namespace Laplace.Endpoints.OpenAICompat.Tests;

public sealed class IngestCategoryApiTests
{
    [Fact]
    public async Task PlanSourceAsync_RejectsOptInBulkCategory()
    {
        var studio = new RecipeStudioService();
        var ex = await Assert.ThrowsAsync<ArgumentException>(() => studio.PlanSourceAsync("category:opt-in"));
        Assert.Contains("opt-in", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void GetEstate_ParsesCanonicalCategoriesAndOptInFlags()
    {
        var recipesDir = RecipeStudioService.ResolveRecipesDir();
        Assert.NotNull(recipesDir);
        var estate = new RecipeStudioService().GetEstate();
        var byName = estate.Sources.ToDictionary(static s => s.Name, StringComparer.Ordinal);

        Assert.True(byName.ContainsKey("agent-transcripts"));
        if (!string.IsNullOrEmpty(byName["unicode"].Category))
        {
            Assert.Equal("geography", byName["natural-earth"].Category);
            Assert.Equal("geography", byName["geonames"].Category);
            Assert.True(byName["universal-dependencies"].Foundation);
            Assert.False(byName["hatecheck"].Foundation);
            Assert.Equal("social", byName["hatecheck"].Category);
            Assert.True(byName["agent-transcripts"].OptIn);
            Assert.False(byName["agent-transcripts"].Foundation);
        }
    }
}
