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

    /// <summary>Group label: the JACK suite (backend + front end + the mode-locked apps).</summary>
    public const string GroupJack = "The JACK suite";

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

        // =====================================================================
        // The JACK suite — backend + front end (In development)
        // =====================================================================
        new TechItem(
            Id: "jack-core",
            Name: "JACK.Core",
            Codename: "",
            Group: GroupJack,
            Status: TechStatus.InDevelopment,
            Tagline: "The headless backend authority for everything around a coin.",
            WhatItIs:
            [
                "JACK.Core is the headless authority that sits behind the JACK suite. It has no user interface " +
                "of its own — it is the audited engine that does the sensitive work, so the surfaces in front of " +
                "it can stay thin.",

                "It is designed once and shared across every JACK application. Whichever face a deployment wears, " +
                "the security-critical machinery underneath is the same backend."
            ],
            WhatItDoes:
            [
                "Owns the security and HMAC layer that protects requests between front end and backend.",
                "Keeps a hash-chained audit trail, so the record of what happened is tamper-evident.",
                "Runs a unified ledger as the single account of balances and movements.",
                "Provides the identity and authentication stack for accounts and sessions.",
                "Exposes RPC and a wallet channel to talk to coin nodes, plus push notifications and KYC.",
                "Offers a mode-composition API so one binary can be assembled into any of the suite's applications.",
            ],
            HowItWorks:
            [
                "JACK.Core is deliberately split from its front end: one audited backend does the work that " +
                "matters, and a separate surface presents it. The two are wired together through the " +
                "mode-composition API, which selects which feature modules a given deployment exposes.",

                "Because the backend is headless, the same trusted code path serves the wallet, the exchange, " +
                "the staking and masternode tools and the prediction market — they differ in what they show, " +
                "not in the authority they rely on."
            ],
            PartOf: "The JACK suite — the backend half of every JACK application.",
            RelatedIds: ["jack-frontend", "jack-webwallet", "jack-exchange"]),

        new TechItem(
            Id: "jack-frontend",
            Name: "JACK.FrontEnd",
            Codename: "",
            Group: GroupJack,
            Status: TechStatus.InDevelopment,
            Tagline: "One universal surface that locks to a mode at startup and runs over JACK.Core.",
            WhatItIs:
            [
                "JACK.FrontEnd is a single universal front-end surface that runs over JACK.Core. Rather than " +
                "shipping five separate applications, it ships one that can become any of them — the mode is " +
                "chosen at startup and held for the life of the process.",

                "Combined with JACK.Core, it is what the suite's individual applications actually are: " +
                "the same front end and the same backend, locked into one role."
            ],
            WhatItDoes:
            [
                "Presents the user-facing surface — pages, theme and interactions — for whichever mode it's running.",
                "Locks to a single mode at startup (wallet, exchange, masternode, staking or markets) for the whole process.",
                "Uses [FeatureMode] gating so only the active mode's surfaces are reachable; the others stay closed off.",
                "Carries your coin's branding rather than presenting a generic tool.",
                "Delegates all the sensitive work to JACK.Core, staying a thin, presentation-focused layer.",
            ],
            HowItWorks:
            [
                "At startup a flag or configuration value selects the mode, and that choice is fixed for the " +
                "running instance. From then on, [FeatureMode] attributes gate each mode's surfaces, so a " +
                "wallet deployment exposes only wallet features and an exchange deployment only exchange features.",

                "This is what lets one codebase become five products: deploy the same front end five times, each " +
                "locked to a different mode, each talking to JACK.Core, each branded as the coin it serves."
            ],
            PartOf: "The JACK suite — the front-end half of every JACK application.",
            RelatedIds: ["jack-core", "jack-webwallet", "jack-masternodeshares", "jack-stakepool", "jack-exchange", "jack-polymarket"]),

        // =====================================================================
        // The JACK suite — the five mode-locked applications (Planned)
        // =====================================================================
        new TechItem(
            Id: "jack-webwallet",
            Name: "JACK.WebWallet",
            Codename: "",
            Group: GroupJack,
            Status: TechStatus.Planned,
            Tagline: "A browser-based wallet for your coin — nothing to install.",
            WhatItIs:
            [
                "JACK.WebWallet is the wallet mode of the suite: a browser-based wallet for your coin. Holders " +
                "create a wallet, check their balance, and send and receive from any device, with nothing to " +
                "install. It's the simplest way to give people a usable wallet on day one, branded as your coin."
            ],
            WhatItDoes:
            [
                "Lets holders create a wallet and manage it entirely in the browser, on desktop or mobile.",
                "Shows balances and a running transaction history per account.",
                "Sends and receives, building and broadcasting transactions to your coin's own nodes.",
                "Shows confirmations as they arrive on chain.",
                "Wears your coin's branding — it's your wallet, not a generic one.",
            ],
            HowItWorks:
            [
                "It is JACK.FrontEnd locked to wallet mode over JACK.Core. The backend talks to your coin's nodes " +
                "over RPC through the wallet channel, builds and broadcasts transactions, and tracks confirmations; " +
                "the front end is the hosted door to the same chain the desktop wallets use.",

                "That makes it a hosted front door for the people who'll never download a daemon but still want to " +
                "hold and spend the coin."
            ],
            PartOf: "The JACK suite — wallet mode of JACK.FrontEnd over JACK.Core.",
            RelatedIds: ["jack-frontend", "jack-core"]),

        new TechItem(
            Id: "jack-masternodeshares",
            Name: "JACK.MasternodeShares",
            Codename: "",
            Group: GroupJack,
            Status: TechStatus.Planned,
            Tagline: "Managed, shared masternodes — earn without running hardware.",
            WhatItIs:
            [
                "JACK.MasternodeShares is the masternode mode of the suite: managed, shared masternodes for your " +
                "coin. Nodes are hosted and monitored for you, and rewards are split fairly by contribution, so " +
                "holders can earn from masternodes without owning a whole node or babysitting an uptime."
            ],
            WhatItDoes:
            [
                "Hosts and monitors masternodes so holders don't run their own always-on servers.",
                "Records each participant's stake toward the shared collateral.",
                "Splits block rewards by contribution, transparently.",
                "Lets small holders take part in masternodes that would normally need fixed collateral.",
            ],
            HowItWorks:
            [
                "It is JACK.FrontEnd locked to masternode mode over JACK.Core. A masternode normally needs a fixed " +
                "collateral and an always-on server; this takes both off the holder's plate — the platform keeps " +
                "the nodes up and monitored while JACK.Core's ledger records who contributed what.",

                "When rewards arrive they're divided across participants by their share, on the books, so the split " +
                "is auditable rather than taken on trust."
            ],
            PartOf: "The JACK suite — masternode mode of JACK.FrontEnd over JACK.Core.",
            RelatedIds: ["jack-frontend", "jack-stakepool", "jack-core"]),

        new TechItem(
            Id: "jack-stakepool",
            Name: "JACK.StakePool",
            Codename: "",
            Group: GroupJack,
            Status: TechStatus.Planned,
            Tagline: "Pooled staking — small holders stake together and share the rewards.",
            WhatItIs:
            [
                "JACK.StakePool is the staking mode of the suite: pooled staking for your coin. Small holders " +
                "stake together and share the rewards, earning by helping secure the network even when they " +
                "couldn't stake meaningfully on their own."
            ],
            WhatItDoes:
            [
                "Pools the stake of many small holders so they can earn together.",
                "Keeps the staking wallet online for them, so no one has to leave their own machine running.",
                "Tracks each participant's contribution to the pool.",
                "Shares staking rewards out by contribution, transparently.",
            ],
            HowItWorks:
            [
                "It is JACK.FrontEnd locked to staking mode over JACK.Core. Proof-of-stake normally needs a wallet " +
                "left online to be eligible for rewards; the pool keeps that wallet up on everyone's behalf and " +
                "JACK.Core's ledger records each holder's share.",

                "Rewards are then distributed by contribution on the same auditable ledger, so participants earn a " +
                "fair slice without running anything themselves."
            ],
            PartOf: "The JACK suite — staking mode of JACK.FrontEnd over JACK.Core.",
            RelatedIds: ["jack-frontend", "jack-masternodeshares", "jack-core"]),

        new TechItem(
            Id: "jack-exchange",
            Name: "JACK.Exchange",
            Codename: "",
            Group: GroupJack,
            Status: TechStatus.Planned,
            Tagline: "A branded order-book venue so your coin has somewhere to trade.",
            WhatItIs:
            [
                "JACK.Exchange is the exchange mode of the suite: a branded trading venue for your coin. Buyers " +
                "and sellers post orders, the order book matches them, and balances settle — the machinery a " +
                "market needs, ready to brand as your own exchange so your coin has somewhere to change hands " +
                "from the start."
            ],
            WhatItDoes:
            [
                "Runs an order book with market and limit orders, matched on price-time priority.",
                "Credits deposits when they confirm on chain and processes withdrawals back out.",
                "Keeps per-account balances on an auditable ledger.",
                "Gives a new coin a venue on day one instead of waiting on a third party to list it.",
            ],
            HowItWorks:
            [
                "It is JACK.FrontEnd locked to exchange mode over JACK.Core. The backend runs the matching engine " +
                "and settles trades against its ledger, while the wallet channel handles deposits and withdrawals " +
                "to and from your coin's chain.",

                "A new coin's hardest early problem is having anywhere to trade at all; this provides a branded " +
                "venue so it does, under your control rather than someone else's."
            ],
            PartOf: "The JACK suite — exchange mode of JACK.FrontEnd over JACK.Core.",
            RelatedIds: ["jack-frontend", "jack-polymarket", "jack-core"]),

        new TechItem(
            Id: "jack-polymarket",
            Name: "JACK.PolyMarket",
            Codename: "",
            Group: GroupJack,
            Status: TechStatus.Planned,
            Tagline: "A prediction market — a real reason to hold and use your coin.",
            WhatItIs:
            [
                "JACK.PolyMarket is the markets mode of the suite: a prediction market for your coin. People " +
                "stake on the outcome of real-world events, and the winners share the pot when a market resolves. " +
                "It gives the coin a genuine use that isn't just speculation on the coin itself — an activity " +
                "people come back for."
            ],
            WhatItDoes:
            [
                "Runs yes/no markets on real-world questions, each with a close time and a resolution.",
                "Lets holders back the side they believe in with your coin.",
                "Pays the winning side from the pool when a market resolves.",
                "Gives the coin a reason to be spent and held beyond trading it.",
            ],
            HowItWorks:
            [
                "It is JACK.FrontEnd locked to markets mode over JACK.Core. Each market is a question with a close " +
                "time; holders stake your coin on an outcome, the stakes are held on JACK.Core's ledger, and on " +
                "resolution the pool is paid out to the correct side.",

                "Because settlement runs on the same audited ledger as the rest of the suite, the payout is " +
                "transparent rather than taken on trust."
            ],
            PartOf: "The JACK suite — markets mode of JACK.FrontEnd over JACK.Core.",
            RelatedIds: ["jack-frontend", "jack-exchange", "jack-core"]),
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
