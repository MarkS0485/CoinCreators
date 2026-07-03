using System.Reflection;
using Foundry.Core.Models;
using Foundry.Core.Services.Api.Hmac;
using Microsoft.OpenApi.Models;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace Foundry.Core.Services.Api.Docs;

/// <summary>
/// Wires Swashbuckle (Swagger generator + Swagger UI) for the public, HMAC-authenticated
/// <c>/api/v1</c> surface. The generated OpenAPI document is filtered to ONLY the
/// <c>/api/v1/*</c> endpoints (the MVC Razor controllers and the anonymous analytics beacon are
/// excluded so the document stays focused), and is fed the project's XML doc file so the existing
/// <c>///</c> comments become endpoint/parameter/response descriptions. The bespoke
/// <c>X-CC-*</c> HMAC scheme is documented as an OpenAPI security scheme with a full
/// "how to sign a request" walk-through, so a reader can authenticate from the document alone.
/// </summary>
public static class OpenApiExtensions
{
    /// <summary>The OpenAPI document name (used in the JSON path and the UI).</summary>
    public const string DocumentName = "v1";

    /// <summary>Route the Swagger UI is served at (interactive "try it out" console).</summary>
    public const string SwaggerUiRoute = "docs/api";

    /// <summary>Route template the OpenAPI JSON is served at.</summary>
    public const string SwaggerJsonRoute = "/docs/api/{documentName}/swagger.json";

    /// <summary>Concrete JSON URL for the v1 document (used by the UI + links).</summary>
    public const string SwaggerJsonUrlV1 = "/docs/api/v1/swagger.json";

    /// <summary>The OpenAPI security-scheme id for the HMAC envelope.</summary>
    public const string HmacSchemeId = "CoinGeneratorsHmac";

    /// <summary>Register the OpenAPI generator for the reseller API surface.</summary>
    public static IServiceCollection AddCoinGeneratorsOpenApi(this IServiceCollection services)
    {
        services.AddEndpointsApiExplorer();
        services.AddSwaggerGen(options =>
        {
            options.SwaggerDoc(DocumentName, new OpenApiInfo
            {
                Title = $"{SiteInfo.Brand} API",
                Version = "v1",
                Description = ApiDescription,
                Contact = new OpenApiContact
                {
                    Name = $"{SiteInfo.Brand} support",
                    Email = SiteInfo.SupportEmail,
                    Url = new Uri(SiteInfo.SiteUrl),
                },
            });

            // Only document the HMAC-authenticated /api/v1 surface. Everything else (Razor/MVC
            // page controllers, the anonymous /api/analytics beacon) is filtered out so the
            // document is exactly the programmatic reseller API a developer integrates against.
            options.DocInclusionPredicate((_, apiDesc) =>
            {
                var path = apiDesc.RelativePath ?? string.Empty;
                return path.StartsWith("api/v1", StringComparison.OrdinalIgnoreCase);
            });

            // Document the bespoke HMAC scheme as an API-key-style security scheme on the signature
            // header, with a full signing walk-through in the description, then require it globally.
            options.AddSecurityDefinition(HmacSchemeId, new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.ApiKey,
                In = ParameterLocation.Header,
                Name = HmacHeaders.Signature,
                Description = HmacSchemeDescription,
            });
            options.AddSecurityRequirement(new OpenApiSecurityRequirement
            {
                [new OpenApiSecurityScheme
                {
                    Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = HmacSchemeId },
                }] = Array.Empty<string>(),
            });

            // Surface the other three signing headers + the optional idempotency header on every
            // operation so the "try it out" console lets a reader supply a fully-signed request.
            options.OperationFilter<HmacHeadersOperationFilter>();

            // Feed the project's XML doc file so /// comments become OpenAPI descriptions.
            var xmlFile = $"{Assembly.GetExecutingAssembly().GetName().Name}.xml";
            var xmlPath = Path.Combine(AppContext.BaseDirectory, xmlFile);
            if (File.Exists(xmlPath))
            {
                options.IncludeXmlComments(xmlPath, includeControllerXmlComments: true);
            }

            options.SupportNonNullableReferenceTypes();
            options.CustomSchemaIds(t => t.FullName?.Replace('+', '.'));
        });

        return services;
    }

    /// <summary>
    /// Map the OpenAPI JSON endpoint and the skinned Swagger UI at <c>/docs/api</c>. The UI is
    /// restyled to the CoinGenerators palette via an injected stylesheet (served from wwwroot).
    /// </summary>
    public static WebApplication UseCoinGeneratorsOpenApi(this WebApplication app)
    {
        app.UseSwagger(options =>
        {
            options.RouteTemplate = "docs/api/{documentName}/swagger.json";
        });

        app.UseSwaggerUI(options =>
        {
            options.RoutePrefix = SwaggerUiRoute;
            options.SwaggerEndpoint(SwaggerJsonUrlV1, $"{SiteInfo.Brand} API v1");
            options.DocumentTitle = $"{SiteInfo.Brand} API reference";
            // On-brand skin + topbar restyle (dark header, brand accent, Inter font, hidden logo).
            options.InjectStylesheet("/assets/swagger-coingen.css");
            options.EnableTryItOutByDefault();
            options.DefaultModelsExpandDepth(0);
        });

        return app;
    }

    private static string ApiDescription =>
        $"""
        Programmatic build API for {SiteInfo.Brand} ({SiteInfo.Version}). Reseller / white-label
        accounts can submit coin builds, track their status, download artifacts, manage build-token
        credits and read the catalogue  -  every call authenticated with the HMAC-SHA256 envelope
        documented under **Authorize**.

        All responses are JSON; errors are RFC 7807 `application/problem+json` with a stable `code`
        extension. Builds are idempotent via the optional `Idempotency-Key` header, and are
        rate-limited per reseller.

        Support: {SiteInfo.SupportEmail}
        """;

    /// <summary>
    /// The full HMAC signing walk-through shown in the Swagger "Authorize" dialog. Kept verbatim
    /// in sync with <see cref="HmacCanonicalRequest"/> + <see cref="ApiHmacAuthenticationHandler"/>.
    /// </summary>
    private static string HmacSchemeDescription =>
        """
        Every request is signed with HMAC-SHA256 over a canonical string, using the secret returned
        once when your API key is issued (or rotated via `POST /api/v1/account/rotate-key`).

        **Send four headers on every call (HTTPS only):**

        - `X-CC-Key`  -  your public API key id
        - `X-CC-Timestamp`  -  current unix time in **seconds** (must be within +/-90s of server time)
        - `X-CC-Nonce`  -  a unique random value per request (replay-guarded for 180s)
        - `X-CC-Signature`  -  base64 HMAC-SHA256 of the canonical string (this field)

        **Canonical string (joined with `|`):**

        ```
        METHOD|path|canonicalQuery|SHA256hex(body)|unixSeconds|nonce|keyId
        ```

        where `METHOD` is upper-cased, `path` is the request path (e.g. `/api/v1/builds`),
        `canonicalQuery` is the query with keys sorted ordinal and values url-decoded-then-re-encoded
        (empty string when none), `SHA256hex(body)` is the lower-case hex SHA-256 of the raw request
        body (the hash of an empty body for GET), and the last three fields echo your timestamp,
        nonce and key id.

        **Signature** = `Base64( HMAC_SHA256( secret, canonicalString ) )`.

        **Worked example**  -  `POST /api/v1/builds` with body `{"identity":{"name":"Acme"}}`:

        ```
        canonical = "POST|/api/v1/builds||<sha256hex-of-body>|1733846400|6f1c...|cc_live_abcd"
        X-CC-Signature = Base64(HMAC_SHA256(secret, canonical))
        ```

        A bad/expired/missing signature returns `401` with a `code` such as
        `security.hmac.signature-mismatch`, `security.hmac.timestamp-skew` or
        `security.hmac.nonce-replayed`.
        """;
}

/// <summary>
/// Adds the three remaining HMAC envelope headers (key, timestamp, nonce) and the optional
/// <c>Idempotency-Key</c> header to every documented operation, so the Swagger "try it out"
/// console exposes a field for each part of a signed request. The signature header itself is
/// already modelled by the security scheme.
/// </summary>
public sealed class HmacHeadersOperationFilter : IOperationFilter
{
    /// <inheritdoc />
    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        operation.Parameters ??= [];

        void AddHeader(string name, string description, bool required)
        {
            if (operation.Parameters.Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                return;
            }
            operation.Parameters.Add(new OpenApiParameter
            {
                Name = name,
                In = ParameterLocation.Header,
                Required = required,
                Description = description,
                Schema = new OpenApiSchema { Type = "string" },
            });
        }

        AddHeader(HmacHeaders.Key, "Your public API key id.", required: true);
        AddHeader(HmacHeaders.Timestamp, "Unix time in seconds (+/-90s of server time).", required: true);
        AddHeader(HmacHeaders.Nonce, "Unique random value per request (replay-guarded 180s).", required: true);

        // The builds endpoint honours an idempotency key; advertise it everywhere it is harmless.
        AddHeader("Idempotency-Key", "Optional. Repeat a key to safely retry without double-spending a token.", required: false);
    }
}
