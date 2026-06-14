namespace Foundry.Core.Models.Tech;

/// <summary>
/// The single source of truth for the public Technology section. Every package's prose
/// lives here, so the owner refines copy in one file; the hub and the detail template are
/// purely data-driven over <see cref="All"/>.
/// </summary>
/// <remarks>
/// Tone: plain, factual, engineering-honest — concept and capability, not implementation
/// secrets. Facts to keep in sync: current version 0.9.99 Alpha 2; 22 build-proven bases; the recipe
/// schema id is <c>coincreators-recipe/v1</c> (frozen). Pricing is owned by Pricing.cs, not here.
/// </remarks>
public static class TechCatalog
{
    /// <summary>Group label: the live foundry (website + engine).</summary>
    public const string GroupFoundry = "The foundry";

    /// <summary>Every package in the platform, in display order within its group.</summary>
    public static IReadOnlyList<TechItem> All { get; } =
    [
        // =====================================================================
        // The foundry — Live
        // =====================================================================
        new TechItem(
            Id: "coingenerators",
            Name: "CoinGenerators",
            Codename: "Foundry.Core",
            Group: GroupFoundry,
            Status: TechStatus.Live,
            Tagline: "The self-serve front end of the coin foundry — describe a coin, and it gets built.",
            WhatItIs:
            [
                "CoinGenerators is the website you're on: the self-serve front door to the foundry. " +
                "You describe the coin you want — its name and ticker, its economics, its consensus and " +
                "algorithm — and it takes that description all the way to a finished, buildable coin.",

                "It's built to need no human in the loop on a standard build. You configure, you pay, and " +
                "the platform does the rest end to end, publishing the result back to your account."
            ],
            WhatItDoes:
            [
                "Captures your coin specification through a guided flow and validates it before anything is built.",
                "Compiles your choices into a frozen coincreators-recipe/v1 document — the exact, replayable contract for your coin.",
                "Takes payment receive-only, reading confirmations from public block-explorer data; it holds no wallets and custodies no funds.",
                "Queues the build and runs it through the Forge engine without manual intervention.",
                "Publishes the results — Windows, Linux and macOS wallets — plus a private repository you own.",
                "Keeps your coin current: on your cadence it re-runs your recipe against the newer upstream base, and if the patch re-applies and the rebuilt chain is accepted, it republishes the source, the patch as a changelog, and rebuilt wallets.",
            ],
            HowItWorks:
            [
                "CoinGenerators is an ASP.NET Core MVC application sitting over the Forge engine through an " +
                "in-process pipeline. Your spec becomes a recipe, the recipe is validated, and the build runs " +
                "without a person touching it on a standard order.",

                "Because everything downstream is driven by the recipe document, the same specification " +
                "produces the same coin every time — the site is the human-friendly way to author that recipe, " +
                "and Forge is what turns it into source you can compile."
            ],
            PartOf: "The foundry — the live half of the platform.",
            RelatedIds: ["forge"]),

        new TechItem(
            Id: "forge",
            Name: "Forge",
            Codename: "Forge.Core",
            Group: GroupFoundry,
            Status: TechStatus.Live,
            Tagline: "The generation engine — turns a recipe into a complete, forkable coin.",
            WhatItIs:
            [
                "Forge is the engine underneath CoinGenerators — a from-scratch library that takes a recipe " +
                "and produces a complete, forkable cryptocurrency. It is the part that actually does the work: " +
                "everything the website promises, Forge delivers.",

                "It forks a proven base rather than inventing a chain from nothing, then customises that base " +
                "to your specification and emits real, buildable C++ daemon source — not a template fill-in."
            ],
            WhatItDoes:
            [
                "Forks one of 22 build-proven bases — sixteen proof-of-work (Bitcoin, Litecoin, Monacoin, Groestlcoin, Namecoin, DigiByte, Vertcoin, Dogecoin, eCash, Bitcoin Gold, Feathercoin, Verge, Pepecoin, Florincoin, Komodo and Myriadcoin), two masternode (Dash, Syscoin), three proof-of-stake (PIVX, Particl, Peercoin) and a token base (Ravencoin).",
                "Applies your customisations: supply and emission, block timing, network parameters, address prefixes, branding.",
                "Mines a genuine proof-of-work genesis block — a real chain origin, not a placeholder.",
                "Emits buildable daemon source across the proof-of-work, proof-of-stake, masternode, token and contract families.",
                "Supports a wide range of algorithms — sha256d, scrypt, X11, X16R, Quark, Groestl, Lyra2REv2, NeoScrypt, Verthash, Equihash and multi-algorithm chains — including CPU-only ones.",
                "Keeps a coin current with upstream: re-runs your recipe against the newer base and patches by exact anchors, so an update re-applies cleanly or fails loudly.",
            ],
            HowItWorks:
            [
                "At a high level the pipeline is: recipe in, validate, select the base tree, hand off to the " +
                "generator for that coin family, mine the genesis block, and emit the source. Validation comes " +
                "first so a malformed or contradictory spec is caught before any build effort is spent.",

                "The most correctness-critical step is the genesis mine. The generated daemon asserts on its own " +
                "genesis at startup, so a chain that's wrong by even a single bit can't quietly ship — it simply " +
                "won't come up. That self-check is what lets the build run unattended with confidence.",

                "Forge is organised into clear parts: a genesis miner, an algorithm catalogue, per-family code " +
                "generators, and a command-line interface for running generation directly. The website drives " +
                "those same parts in process; the CLI is the engine on its own.",

                "Updating a coin is the same machinery in reverse. A generated coin is a fork of its upstream base " +
                "with Forge's chain-identity changes patched in by exact anchors — never a brittle line diff. When " +
                "upstream releases a newer version, Forge re-runs the recipe against that newer base: the patch " +
                "either re-applies cleanly or fails loudly on a moved anchor, so a coin's buildability depends only " +
                "on upstream. A clean update recompiles and republishes — source, the patch as a changelog, and " +
                "freshly compiled wallets."
            ],
            PartOf: "The foundry — the engine powering CoinGenerators.",
            RelatedIds: ["coingenerators"]),
    ];

    /// <summary>Find an item by its URL slug, case-insensitively. Returns null if not found.</summary>
    public static TechItem? Find(string? id) =>
        string.IsNullOrWhiteSpace(id)
            ? null
            : All.FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>The distinct group labels, in first-seen (display) order.</summary>
    public static IReadOnlyList<string> Groups { get; } =
        All.Select(t => t.Group).Distinct().ToArray();

    /// <summary>All items in a given group, in catalog order.</summary>
    public static IReadOnlyList<TechItem> InGroup(string group) =>
        All.Where(t => string.Equals(t.Group, group, StringComparison.Ordinal)).ToArray();
}
