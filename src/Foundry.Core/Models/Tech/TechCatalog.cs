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

    /// <summary>Group label: the JACK suite (the secure JACK.Core + the services built on it).</summary>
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
        // The JACK suite — Just Another Crypto Kit. JACK.Core is in development;
        // everything built on it is planned. Every JACK service shares the same
        // common thread: full auditing, KYC compliance, extensive logging and
        // real-time Slack/Discord integration.
        // =====================================================================
        new TechItem(
            Id: "jack-core",
            Name: "JACK.Core",
            Codename: "JACK.Core",
            Group: GroupJack,
            Status: TechStatus.InDevelopment,
            Tagline: "The secure command-and-control core behind every JACK service.",
            WhatItIs:
            [
                "JACK.Core — Just Another Crypto Kit — is a .NET 10 library and the secure foundation for the " +
                "whole JACK family. It handles everything that must be securely executed and communicated, and " +
                "provides the abstraction that makes doing so safe.",

                "It is defensively coded by design: warnings are treated as errors everywhere and it is kept as " +
                "pedantic as possible, with the analyzer and advice library treated as the authority rather than " +
                "the enemy. The security-critical work lives here once, so every surface in front of it can stay thin."
            ],
            WhatItDoes:
            [
                "Acts as the command-and-control engine for the suite — everything sensitive flows through its pipeline.",
                "Handles auditing, communications and RPC for every service built on it.",
                "Provides the secure abstraction that lets the surfaces above it execute and communicate safely.",
                "Gives every JACK service full auditing, KYC compliance and extensive logging out of the box.",
                "Wires in real-time Slack and Discord integration so operators see what's happening as it happens.",
            ],
            HowItWorks:
            [
                "JACK.Core is a command-and-control engine, not a data layer. By deliberate design it cannot touch " +
                "the database at all — everything flows through the pipeline instead. That single constraint is " +
                "what keeps the trust boundary clean: the Core executes and communicates, and nothing routes around it.",

                "Because the same audited code path serves every JACK service, the wallet, the exchange, the " +
                "masternode tools and the prediction market all rely on one backend authority. They differ in what " +
                "they present, not in the security machinery they depend on."
            ],
            PartOf: "The JACK suite — the secure core every other JACK service is built on.",
            RelatedIds: ["jack-encryption", "jack-rpconly", "jack-webwallet", "forge"]),

        new TechItem(
            Id: "jack-encryption",
            Name: "JACK.Encryption",
            Codename: "JACK.Encryption",
            Group: GroupJack,
            Status: TechStatus.Planned,
            Tagline: "End-to-end and in-flight encryption for the whole stack.",
            WhatItIs:
            [
                "JACK.Encryption is the encryption engine for the suite — both high-level and low-level. It lets " +
                "everything across the stack be end-to-end encrypted, with opportunistic in-flight encryption on " +
                "top.",

                "It is the shared cryptographic layer the rest of the JACK services lean on, so encryption is a " +
                "property of the platform rather than something each service has to reinvent."
            ],
            WhatItDoes:
            [
                "Provides end-to-end encryption across the whole stack.",
                "Adds opportunistic in-flight encryption to protect data on the wire.",
                "Exposes both high-level and low-level primitives so services pick the right tool for the job.",
                "Gives the rest of the JACK suite one consistent encryption layer to build on.",
            ],
            HowItWorks:
            [
                "JACK.Encryption sits underneath the suite as a dual high-level / low-level engine. Services that " +
                "want simple, safe defaults use the high-level surface; those that need fine control reach for the " +
                "low-level primitives — both backed by the same engine.",

                "End-to-end encryption keeps payloads sealed between the endpoints that matter, while the " +
                "opportunistic in-flight layer encrypts the transport whenever it can, so traffic is protected by " +
                "default rather than by exception."
            ],
            PartOf: "The JACK suite — the shared encryption layer beneath the services.",
            RelatedIds: ["jack-core", "jack-rpconly", "jack-exchange"]),

        new TechItem(
            Id: "jack-rpconly",
            Name: "JACK.RPCOnly",
            Codename: "JACK.RPCOnly",
            Group: GroupJack,
            Status: TechStatus.Planned,
            Tagline: "Run wallets off the web server — a breach yields the website, never the keys.",
            WhatItIs:
            [
                "JACK.RPCOnly is a reference-frame-design client built on a simple principle: you should never run " +
                "wallets on the web server. It is the answer to that problem — the public-facing surface talks to " +
                "the wallet over RPC while the Core that actually holds the keys runs elsewhere, behind the lines.",

                "It behaves much like a microservice split, except the underlying network is the public internet. " +
                "The wallet, carrying the encrypted library, runs on Windows or Linux on a web server, and the " +
                "library does the talking."
            ],
            WhatItDoes:
            [
                "Keeps wallets off the web server entirely, running the Core elsewhere and reaching it over RPC.",
                "Validates built-in certificates and begins key exchange once notified, before any sensitive traffic flows.",
                "Carries every exchange over full HMAC, so messages between the website and the Core are authenticated.",
                "Runs on Windows or Linux on a web server, embedding the encrypted library as the client.",
                "Contains a breach: an attacker who takes the website gets only the website — not the client, the coins or the database.",
            ],
            HowItWorks:
            [
                "The model is a reference frame: the public website is a thin client, and the real authority — " +
                "JACK.Core — lives on a separate machine behind the lines. When the client is notified, JACK.Core " +
                "validates its built-in certificates and begins a key exchange, after which the two talk over full HMAC.",

                "Because the library does all the talking, taking the website yields nothing of value. The keys, the " +
                "coins and the database are on the other side of the RPC boundary — like microservices, but with the " +
                "public internet as the network between them."
            ],
            PartOf: "The JACK suite — the secure RPC client that keeps wallets off the web server.",
            RelatedIds: ["jack-core", "jack-encryption", "jack-webwallet"]),

        new TechItem(
            Id: "jack-webwallet",
            Name: "JACK.WebWallet",
            Codename: "JACK.WebWallet",
            Group: GroupJack,
            Status: TechStatus.Planned,
            Tagline: "A clean, hardened web wallet — multi-sig, MFA, custodian and cold storage.",
            WhatItIs:
            [
                "JACK.WebWallet is an ASP.NET 10 web wallet, defensively coded throughout. It does balance " +
                "tracking, multi-signature, multi-factor authentication and multi-stage authorisation — clean and " +
                "simple, with full audit tools.",

                "It is built on the reference-frame design via JACK.Core and JACK.RPCOnly. Nothing flashy: solid " +
                "engineering with plenty of room to grow."
            ],
            WhatItDoes:
            [
                "Tracks balances and presents a clean, simple wallet for holders.",
                "Supports multi-signature, two-factor authentication and multi-stage authorisation.",
                "Offers custodian and cold-storage options alongside everyday spending.",
                "Lets you broadcast your own transactions via our node.",
                "Ships with full audit tools so every action is accountable.",
            ],
            HowItWorks:
            [
                "JACK.WebWallet is the web surface of the reference-frame design: it runs on the web server and " +
                "talks to the keys through JACK.RPCOnly, so the wallet authority sits behind the lines in JACK.Core " +
                "rather than on the public host.",

                "On top of that secure base it layers the wallet features holders expect — multi-sig, MFA, " +
                "multi-stage authorisation, custodian and cold storage — and lets you broadcast transactions through " +
                "our node. It's deliberately uncomplicated, with headroom to grow."
            ],
            PartOf: "The JACK suite — the hardened web wallet on JACK.Core + JACK.RPCOnly.",
            RelatedIds: ["jack-core", "jack-rpconly", "jack-encryption"]),

        new TechItem(
            Id: "jack-masternodehost",
            Name: "JACK.MasternodeHost",
            Codename: "JACK.MasternodeHost",
            Group: GroupJack,
            Status: TechStatus.Planned,
            Tagline: "Hands-off masternode hosting — nodes online in ~8s, up to 100 per order.",
            WhatItIs:
            [
                "JACK.MasternodeHost is a generic, plain-label masternode hosting service — fully functional and " +
                "hands-off. Customers pay, the platform deploys, and no human intervention is needed in between.",

                "It is basic in features, but what's there works extremely well and is very secure. No customer " +
                "coins are ever stored on the server: we are simply the remote-node provider, so recovery and " +
                "resilience go hand in hand."
            ],
            WhatItDoes:
            [
                "Deploys masternodes automatically the moment a customer pays — no human in the loop.",
                "Runs at high density (500+ nodes per server) and supports dedicated servers via bring-your-own-server.",
                "Brings nodes ready and online in as little as 8 seconds — they wait only for their keys — up to 100 per order.",
                "Auto-recovers and is disaster-proof: redeploying the infrastructure is faster than restoring backups.",
                "Stores no customer coins on the server; we are only the remote-node provider.",
                "Includes auditing and monitoring as standard.",
            ],
            HowItWorks:
            [
                "Payment triggers an automated deployment: the platform stands up the node, and because a node " +
                "waits only for its keys, it can be ready and online in as little as 8 seconds. Density is high — " +
                "500+ nodes per server — and customers who prefer dedicated hardware can bring their own server.",

                "Resilience is the design centre. No customer coins live on the server, so the worst case is " +
                "redeploying infrastructure — which is faster than restoring backups. Auto-recovery, auditing and " +
                "monitoring keep it running. Linux skills are still required: the servers themselves take real work, " +
                "and this helps with that work rather than eliminating it.",

                "Like the rest of the suite, it carries full auditing, KYC compliance, extensive logging and " +
                "real-time Slack/Discord integration through JACK.Core."
            ],
            PartOf: "The JACK suite — automated, plain-label masternode hosting.",
            RelatedIds: ["jack-core", "jack-masternodeshares"]),

        new TechItem(
            Id: "jack-masternodeshares",
            Name: "JACK.MasternodeShares",
            Codename: "JACK.MasternodeShares",
            Group: GroupJack,
            Status: TechStatus.Planned,
            Tagline: "Own a slice of a masternode — fixed-price shares, sell back at face value.",
            WhatItIs:
            [
                "JACK.MasternodeShares is a masternode shares platform. You buy fixed-price shares, and each one " +
                "entitles you to a slice of the pool's payout. When you're done, you sell the share back at face " +
                "value and keep your initial investment plus every coin it earned.",

                "Masternodes are expensive, so the cost is spread over roughly 50 shares. The design is clean, " +
                "simple, elegant and defensively coded."
            ],
            WhatItDoes:
            [
                "Sells fixed-price shares, each entitling the holder to a slice of the pool's payout.",
                "Buys shares back at face value, so you leave with your initial investment plus every coin earned.",
                "Guarantees that, in coin terms (not GBP price), you can't leave with fewer coins than you arrived with — hold one share for one day and you've earned something.",
                "Spreads the cost of an expensive masternode over roughly 50 shares.",
                "Auto-scales: when shares oversubscribe, a new node stands up automatically at the threshold.",
                "Auto-downsizes when more than one node's worth of free shares exists, redistributing holders with the least disruption — the node with the fewest active shares moves first.",
            ],
            HowItWorks:
            [
                "A masternode's collateral is divided into about 50 fixed-price shares. Buy one and you own a slice " +
                "of the pool's rewards; sell it back at face value when you're finished and you walk away with your " +
                "stake plus everything it earned. Measured in coins rather than GBP price, you can't end up with " +
                "fewer than you started with — even a single share held for a single day earns.",

                "The pool sizes itself. When shares oversubscribe, a new node stands up automatically at the " +
                "threshold; when there's more than a node's worth of free shares, it downsizes, moving the node " +
                "with the fewest active shares first so existing holders are disturbed as little as possible.",

                "It uses JACK.Core for auditing, logging, monitoring, hands-off configuration and automated " +
                "deployment, so the whole thing runs with full auditing, KYC compliance, extensive logging and " +
                "real-time Slack/Discord integration."
            ],
            PartOf: "The JACK suite — fractional masternode ownership over JACK.Core.",
            RelatedIds: ["jack-core", "jack-masternodehost"]),

        new TechItem(
            Id: "jack-exchange",
            Name: "JACK.Exchange",
            Codename: "JACK.Exchange",
            Group: GroupJack,
            Status: TechStatus.Planned,
            Tagline: "A lean, human exchange — no bots, no API, just solid trading.",
            WhatItIs:
            [
                "JACK.Exchange is a simple, clean exchange: two pairs, two sets of traders, done. It is highly " +
                "secure and encrypted, with full JACK.Core, WebWallet, RPCOnly and Encryption integration.",

                "It is fast and lightweight by intent. There's no clever trading, no bots, not even an API — it's " +
                "an exchange for humans (and, no doubt, arbitrage)."
            ],
            WhatItDoes:
            [
                "Runs a lean exchange over two pairs and two sets of traders — nothing more than it needs.",
                "Keeps trading highly secure and encrypted, integrating JACK.Core, WebWallet, RPCOnly and Encryption.",
                "Stays fast and lightweight rather than feature-heavy.",
                "Deliberately offers no bots and no API — it's an exchange for people, not automated trading desks.",
            ],
            HowItWorks:
            [
                "The exchange is intentionally minimal: a small set of pairs, matched between human traders, with " +
                "no programmatic API and no bot accommodations. That keeps the surface small, fast and easy to " +
                "reason about.",

                "Security comes from the suite around it — JACK.Core for the audited authority, JACK.RPCOnly to " +
                "keep keys off the public host, JACK.WebWallet for balances and JACK.Encryption on the wire — so a " +
                "lean exchange doesn't mean a soft one."
            ],
            PartOf: "The JACK suite — a lean, human-only exchange over the JACK stack.",
            RelatedIds: ["jack-core", "jack-webwallet", "jack-rpconly", "jack-encryption"]),

        new TechItem(
            Id: "jack-polymarket",
            Name: "JACK.PolyMarket",
            Codename: "JACK.PolyMarket",
            Group: GroupJack,
            Status: TechStatus.Planned,
            Tagline: "Yes/no prediction markets — a cleaner take on Polymarket.",
            WhatItIs:
            [
                "JACK.PolyMarket is a straight Polymarket clone with a different look and approach: safe, " +
                "yes/no-style hedging on the outcome of real-world questions.",

                "Anything that site does, JACK.PolyMarket can do — presented its own way and built on the same " +
                "audited JACK foundation as the rest of the suite."
            ],
            WhatItDoes:
            [
                "Runs yes/no prediction markets on real-world questions.",
                "Supports safe, hedging-style positions on either outcome.",
                "Matches the capabilities of Polymarket, with a different look and approach.",
                "Settles on the JACK foundation, so payouts are auditable rather than taken on trust.",
            ],
            HowItWorks:
            [
                "Each market is a yes/no question. Participants take a side, the stakes are held on the platform, " +
                "and on resolution the pool pays out to the correct outcome — the familiar prediction-market " +
                "mechanic, rebuilt with a cleaner approach.",

                "Because it runs on the JACK foundation, it inherits the suite's full auditing, KYC compliance, " +
                "extensive logging and real-time Slack/Discord integration, so settlement is transparent."
            ],
            PartOf: "The JACK suite — yes/no prediction markets on the JACK foundation.",
            RelatedIds: ["jack-core", "jack-exchange"]),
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
