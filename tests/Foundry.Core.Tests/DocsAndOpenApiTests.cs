using Foundry.Core.Controllers;
using Foundry.Core.Services.Api.Docs;
using Microsoft.AspNetCore.Mvc;

namespace Foundry.Core.Tests;

/// <summary>
/// Focused unit tests for the documentation deliverables (tasks 15 + 17). The test project has no
/// WebApplicationFactory / MVC test host, so these assert the controller actions and the OpenAPI
/// route wiring directly rather than over HTTP (the live 200s were verified manually). They lock in
/// that every docs page action exists + returns a view, and that the Swagger routes are at /docs/api.
/// </summary>
public sealed class DocsAndOpenApiTests : IDisposable
{
    private readonly DocsController _docs = new();

    // DocsController is a Controller (IDisposable); xunit disposes the fixture after each test.
    public void Dispose() => _docs.Dispose();

    [Fact]
    public void Index_returns_a_view()
        => Assert.IsType<ViewResult>(_docs.Index());

    [Theory]
    [MemberData(nameof(DocsActions))]
    public void Every_docs_page_returns_a_view(Func<DocsController, IActionResult> action)
        => Assert.IsType<ViewResult>(action(_docs));

    public static IEnumerable<object[]> DocsActions() =>
    [
        [(Func<DocsController, IActionResult>)(c => c.Index())],
        [(Func<DocsController, IActionResult>)(c => c.GettingStarted())],
        [(Func<DocsController, IActionResult>)(c => c.BuildingACoin())],
        [(Func<DocsController, IActionResult>)(c => c.Downloads())],
        [(Func<DocsController, IActionResult>)(c => c.Discord())],
        [(Func<DocsController, IActionResult>)(c => c.Api())],
        [(Func<DocsController, IActionResult>)(c => c.Support())],
    ];

    [Fact]
    public void Swagger_ui_is_served_under_docs_api()
        => Assert.Equal("docs/api", OpenApiExtensions.SwaggerUiRoute);

    [Fact]
    public void Swagger_json_url_is_the_v1_document_under_docs_api()
        => Assert.Equal("/docs/api/v1/swagger.json", OpenApiExtensions.SwaggerJsonUrlV1);

    [Fact]
    public void Hmac_security_scheme_id_is_defined()
        => Assert.False(string.IsNullOrWhiteSpace(OpenApiExtensions.HmacSchemeId));
}
