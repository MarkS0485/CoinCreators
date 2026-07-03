namespace Foundry.Core.Models.Tech;

/// <summary>
/// The single source of truth for the public Technology section. Every package's prose
/// lives here, so the owner refines copy in one file; the hub and the detail template are
/// purely data-driven over <see cref="All"/>.
/// </summary>
/// <remarks>
/// Tone: plain, factual, engineering-honest  -  concept and capability, not implementation
/// secrets. Facts to keep in sync: current version 1.0.0 RC1; 48 build-proven bases; the recipe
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
        // The foundry  -  Live
        // =====================================================================
        new TechItem(
            Id: "coingenerators",
            Name: "CoinCreators",
            Codename: "Foundry.Core",
            Group: GroupFoundry,
            Status: TechStatus.Live,
            Tagline: "The self-serve front end of the coin foundry  -  describe a coin, and it gets built.",
            WhatItIs:
            [
                "CoinCreators is the website you're on: the self-serve front door to the foundry, built as an " +
                "ASP.NET Core MVC application on .NET 10 with Razor views. You describe the coin you want  -  its " +
                "name and ticker, its consensus family and one of 48 build-proven base chains, its hash " +
                "algorithm, supply and emission, block timing, network magic and address prefixes, branding and " +
                "optional features  -  and the site turns that description into a finished, compilable coin and " +
                "delivers it back to your account.",

                "The guided spec-capture flow is a wizard backed by a strongly-typed CoinRecipeForm: identity, " +
                "coin type and base, branding, the three networks (mainnet, testnet, regtest), economics, " +
                "difficulty, checkpointing, rewards and  -  where the family supports it  -  masternode reward " +
                "splits. Every base advertises a policy of safe bounds and a capability matrix, so the form can " +
                "validate your choices against what that base can actually do before you ever pay. Behind the " +
                "form, accounts are ASP.NET Core Identity with confirmed-email sign-in, optional TOTP " +
                "two-factor authentication and authenticator-app recovery codes, sitting on EF Core over a " +
                "SQLite database (foundry.db) running in WAL mode.",

                "It is built to need no human in the loop on a standard build. You configure, you pay in crypto, " +
                "and the platform does the rest end to end  -  assembling the recipe, validating it, queueing the " +
                "build, generating and compiling the coin, then publishing source and wallet binaries  -  and " +
                "writes the outcome back to your order so you can download it and watch the state change.",

                "CoinCreators custodies nothing. Payment is receive-only: it allocates a fresh address from a " +
                "pool of real Bitcoin or Litecoin addresses and reads confirmations from public block-explorer " +
                "data. It never holds a private key, never moves your funds, and never touches a wallet you own."
            ],
            WhatItDoes:
            [
                "Captures your coin specification through a typed, wizard-style flow and validates each choice against the chosen base's policy (safe bounds and a per-base capability matrix) before anything is built.",
                "Assembles your choices into a frozen coincreators-recipe/v1 JSON document  -  the exact, replayable contract for your coin  -  layering optional blocks (branding, economics, difficulty, checkpointing, rewards, masternode) through discoverable section mappers.",
                "Takes payment receive-only in Bitcoin or Litecoin: it allocates an address from a pool, polls Esplora-compatible explorers (mempool.space, blockstream.info and others) for the deposit, and settles the order on confirmation  -  holding no wallets and custodying no funds.",
                "Prices orders in GBP and snapshots a live crypto rate (from CoinGecko, with Coinbase and Blockchain.info as fallbacks) at allocation time, so the amount due is fixed when you pay.",
                "Runs accounts on ASP.NET Core Identity with confirmed-email sign-in, optional TOTP two-factor authentication, failed-login lockout and rate-limited auth endpoints.",
                "Drives the build through Forge  -  either in-process via the Forge library or dispatched to a remote build agent over a TLS WebSocket using HMAC-signed job frames  -  and tracks each order through a Queued to Building to Ready/Failed state machine.",
                "Publishes the results to your account: the generated C++ daemon source as a downloadable archive, native wallet binaries for Windows, Linux and macOS, and an optional private per-order GitHub repository (named for your order and coin) with the source on dedicated branches and read access granted to your GitHub user.",
                "Keeps your coin current on a maintenance cadence (daily, weekly or monthly): on a clockwork schedule it re-runs your recipe against the newer upstream base, and if the patch re-applies and the rebuilt chain is accepted it republishes source, the patch as a changelog, and freshly compiled wallets.",
                "Records and surfaces operational state throughout  -  payment records, build status, worker heartbeats, update outcomes and a health endpoint  -  using structured Serilog logging.",
            ],
            HowItWorks:
            [
                "CoinCreators is an ASP.NET Core MVC application that sits over the Forge engine. Your input is " +
                "bound to a CoinRecipeForm and handed to a RecipeAssembler, which writes the frozen " +
                "coincreators-recipe/v1 document: a JSON object with the schema id, identity (name, ticker, " +
                "coinbase timestamp, genesis public key), the chosen base and base version, the algorithm, the " +
                "genesis reward in satoshis, and the three network definitions  -  each with its nTime, nBits, " +
                "magic bytes, P2P and RPC ports, bech32 prefix and base58 address/script/secret prefixes. " +
                "Optional sections (branding, economics, difficulty, checkpointing, rewards, masternode) are " +
                "layered in by section mappers discovered at runtime.",

                "Payment is deliberately custody-free. An order allocates an address from a pool of real BTC or " +
                "LTC addresses; a background monitor polls Esplora-compatible block explorers on an interval, " +
                "sums fresh deposits to that address against the expected amount, and settles the order once the " +
                "required confirmations land. Because the site only ever reads public explorer data, it never " +
                "holds a key or moves money  -  it just observes the chain and reacts.",

                "Once paid, the order is queued and a build worker claims it. Generation runs through Forge  -  in " +
                "process when the Forge library is loaded, or dispatched to a remote build agent over a TLS " +
                "WebSocket. That agent channel is authenticated with per-agent HMAC signatures on every frame " +
                "(key id, timestamp, nonce and signature), the recipe schema is checked to be the frozen " +
                "coincreators-recipe/v1, the base must be an available one in the catalog, and the job id is " +
                "constrained to be filesystem-safe  -  so a build instruction can't smuggle in a path or an " +
                "unknown base. The order then walks a Queued to Building to Ready/Failed state machine, with " +
                "compilation producing native wallets per platform.",

                "Because everything downstream is driven by the recipe document, the same specification produces " +
                "the same coin every time: the site is the human-friendly way to author that recipe, Forge is " +
                "what turns it into compilable source, and the deterministic recipe is what makes rebuilds and " +
                "scheduled upstream updates repeatable rather than one-off. Delivery writes the source archive, " +
                "the cross-platform wallets and an optional private GitHub repo back to your order, and a " +
                "maintenance scheduler can re-run the whole pipeline against a newer base on your chosen cadence."
            ],
            PartOf: "The foundry  -  the live half of the platform.",
            RelatedIds: ["forge"]),

        new TechItem(
            Id: "forge",
            Name: "Forge",
            Codename: "Forge.Core",
            Group: GroupFoundry,
            Status: TechStatus.Live,
            Tagline: "The generation engine  -  turns a recipe into a complete, forkable coin.",
            WhatItIs:
            [
                "Forge is the engine underneath CoinCreators  -  a from-scratch set of .NET 10 libraries (the " +
                "Forge.* projects) that takes a recipe and produces a complete, forkable cryptocurrency. It is " +
                "the part that actually does the work: everything the website promises, Forge delivers. The host " +
                "language is C#; the output is real C++ daemon source you can compile with the upstream " +
                "project's own build system.",

                "Rather than inventing a chain from nothing, Forge forks one of 48 build-proven base trees  -  " +
                "real, upstream cryptocurrency codebases pinned to a specific tag or commit  -  and customises " +
                "that base to your specification. It does not fill in a template; it edits the actual source. " +
                "The result is a coin that is a true fork of its parent, carrying only the changes needed to " +
                "give it its own identity, economics and consensus parameters.",

                "Internally Forge is split into focused pieces: Forge.Core orchestrates the pipeline; " +
                "Forge.Protocol holds the recipe schema (CoinSpec) and the build-agent message protocol; " +
                "Forge.Algorithms is the hash-algorithm catalogue; Forge.Genesis mines genesis blocks; " +
                "Forge.Patches produces and applies anchor-tolerant source patches; the Forge.Generators.* " +
                "projects hold the per-family code generators (Pow, Pos, Masternode, Token over a Common base); " +
                "Forge.Update re-derives a coin against newer upstream; Forge.Agent is the build-box agent; and " +
                "Forge.Cli exposes the whole engine on the command line.",

                "The same recipe always produces the same coin. Because the recipe is a frozen, declarative " +
                "document and generation is deterministic, a build is reproducible  -  which is what makes both " +
                "rebuilds and scheduled upstream updates safe to automate."
            ],
            WhatItDoes:
            [
                "Forks one of 48 build-proven bases  -  sixteen proof-of-work (Bitcoin, Litecoin, Monacoin, Groestlcoin, Namecoin, DigiByte, Vertcoin, Dogecoin, eCash, Bitcoin Gold, Feathercoin, Verge, Pepecoin, Florincoin, Komodo and Myriadcoin), twenty masternode (led by Dash and Syscoin), seven proof-of-stake (including PIVX, Particl, Peercoin and Qtum) and five token/asset-layer bases (Ravencoin, Meowcoin, Neoxa, Evrmore and Firo)  -  each pinned to a real upstream tag or commit and backed by its own generator.",
                "Validates the recipe first (RecipeValidator over CoinSpec): required identity, the chosen base and family, a positive reward and consistent network parameters, so a malformed or contradictory spec is caught before any build effort is spent.",
                "Applies your customisations directly into the source: supply and emission, subsidy halving, block target spacing, difficulty retargeting, magic bytes, P2P/RPC ports, bech32 and base58 prefixes, seed nodes, checkpoints, masternode reward splits and full rebranding (binary name, config file, data directory).",
                "Mines a genuine proof-of-work genesis block (Forge.Genesis): for SHA-256d it searches the nonce space in managed C# until the header hash meets the compact-encoded target; for compile-mined algorithms it injects a self-mining loop (GenesisH0) into chainparams so the daemon finds the genesis on first run.",
                "Emits buildable C++ daemon source across the proof-of-work, proof-of-stake, masternode and token/asset families  -  patching the real files (chainparams.cpp/.h, chainparamsbase, args/config, validation, amount limits and the build files) per base, with each generator handling its lineage's quirks.",
                "Supports a broad algorithm catalogue (Forge.Algorithms)  -  sha256d, scrypt, X11/C11/X15, Quark, Groestl, Lyra2REv2, NeoScrypt, Verthash, Equihash, multi-algorithm chains, the ProgPoW family (KawPoW, MeowPoW, EvrProgPoW, FiroPoW) and CPU-only options like YescryptR/Yespower  -  each described with its hardware target and miner notes.",
                "Produces source patches the robust way (Forge.Patches): a coin is a unified diff against its base, but hunks are relocated by context-anchor offset search rather than fixed line numbers, so the patch tolerates upstream drift and is compatible with standard git apply / patch.",
                "Keeps a coin current with upstream (Forge.Update): it re-runs the recipe against the newer base and classifies the result  -  Updated, UpToDate, BlockedOnUpstream (an anchor moved) or Failed  -  so an update either re-applies cleanly or fails loudly instead of silently corrupting the fork.",
                "Runs either embedded in the website or standalone via Forge.Cli (new, update, patchset, apply, validate, algos and an address-prefix solver), and on build boxes as Forge.Agent, which accepts typed, HMAC-signed jobs over a pinned-TLS connection.",
            ],
            HowItWorks:
            [
                "At a high level the pipeline (Forge.Core's GenerationPipeline) is: recipe in, validate, resolve " +
                "the algorithm from the catalogue, select the base tree and its family generator, mine the " +
                "genesis block, then emit the patched source tree. Validation comes first so a malformed or " +
                "contradictory spec  -  a missing ticker, an impossible reward, an inconsistent network  -  is " +
                "caught before any build effort is spent.",

                "The most correctness-critical step is the genesis mine. Forge.Genesis builds the 80-byte block " +
                "header and coinbase transaction, expands the compact nBits into a 256-bit target, and searches " +
                "the nonce space until the proof-of-work hash meets that target. The generated daemon asserts on " +
                "its own genesis hash and merkle root at startup, so a chain that is wrong by even a single bit " +
                "can't quietly ship  -  it simply won't come up. That self-check is what lets the build run " +
                "unattended with confidence. For algorithms Forge doesn't mine in managed code, it instead " +
                "writes a self-mining loop into chainparams so the compiled daemon mines its own genesis on " +
                "first launch and prints the resulting constants.",

                "Generation is per-family and per-base. Forge.Generators.Common holds the shared mechanics  -  " +
                "rebranding the executable in the build files, patching seed nodes, injecting the genesis  -  and " +
                "the Pow, Pos, Masternode and Token projects implement one generator per base chain, each aware " +
                "of its lineage's specifics (for example Dash-family DIP3/LLMQ/BLS masternodes, PIVX's staking " +
                "kernel, or Ravencoin-style asset layers and ProgPoW activation). Every generator copies the " +
                "pinned base tree, applies the recipe knobs to the right C++ files, and records exactly which " +
                "files it touched.",

                "That record is what makes patching and updating reliable (Forge.Patches). A generated coin is " +
                "expressed as a unified diff against its upstream base, scoped to just the files Forge changed " +
                "or added  -  no build artefacts, no .git. When the patch is applied to a fresh checkout, each " +
                "hunk is located by its surrounding context lines with an outward offset search, so it still " +
                "lands even if upstream has shifted the surrounding code; if the context genuinely can't be " +
                "found, the hunk is rejected and reported by file rather than misapplied.",

                "Updating a coin is the same machinery in reverse (Forge.Update). When upstream releases a newer " +
                "version, Forge re-runs the recipe against that newer base and compares what it had to touch " +
                "against what changed upstream. A clean re-derivation classifies as Updated or UpToDate and is " +
                "recompiled and republished  -  source, the patch as a changelog, and freshly compiled wallets; a " +
                "moved anchor classifies as BlockedOnUpstream and surfaces loudly instead of shipping a broken " +
                "fork. A coin's continued buildability therefore depends only on upstream, not on a brittle " +
                "stored diff."
            ],
            PartOf: "The foundry  -  the engine powering CoinCreators.",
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
