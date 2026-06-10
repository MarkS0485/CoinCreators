using Forge.Core;
using Forge.Generators.Masternode;
using Forge.Generators.Pos;
using Forge.Generators.Pow;
using Forge.Generators.Token;
using Forge.Patches;
using Forge.Update;

namespace Forge.Cli;

/// <summary>The <c>forge</c> command-line entry point.</summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Length == 0)
        {
            return Usage();
        }

        try
        {
            return args[0] switch
            {
                "new" => CmdNew(args),
                "update" => CmdUpdate(args),
                "patchset" => CmdPatchset(args),
                "apply" => CmdApply(args),
                "validate" => CmdValidate(args),
                "algos" => CmdAlgos(),
                "address-prefix" => CmdAddressPrefix(args),
                "-h" or "--help" or "help" => Usage(),
                _ => Fail($"unknown command '{args[0]}'"),
            };
        }
        catch (Exception ex) when (ex is IOException or FormatException or KeyNotFoundException or InvalidOperationException)
        {
            return Fail(ex.Message);
        }
    }

    private static int CmdNew(string[] args)
    {
        string? recipe = GetOption(args, "--recipe");
        string? basePath = GetOption(args, "--base");
        string? outPath = GetOption(args, "--out");
        if (recipe is null || basePath is null || outPath is null)
        {
            return Fail("new requires --recipe <f> --base <dir> --out <dir>");
        }

        CoinSpec spec = RecipeLoader.Load(recipe);
        GenerationResult result = BuildPipeline().Run(spec, basePath, outPath);

        if (!result.Success)
        {
            Console.Error.WriteLine("generation failed:");
            foreach (Diagnostic d in result.Diagnostics)
            {
                Console.Error.WriteLine("  " + d);
            }

            return 1;
        }

        // Optional: emit the coin's patch set (Forge's changes vs the base), scoped to the touched files.
        string? patchOut = GetOption(args, "--patchset");
        if (patchOut is not null)
        {
            string patch = TreePatchSet.Create(basePath, outPath, ToPatchEntries(result.Files, basePath));
            File.WriteAllText(patchOut, patch);
            Console.WriteLine($"  patch set written to {patchOut} ({patch.Length} bytes).");
        }

        Console.WriteLine($"Generated {spec.Identity.Name} ({spec.Identity.Ticker}) into {outPath}");
        if (result.Genesis.Count == 0)
        {
            // Exotic-algorithm bases (X11/Quark/X16R) mine their genesis at build time via the
            // daemon (compile-and-mine / GenesisH0); the constants aren't known here.
            Console.WriteLine("  genesis: mined by the daemon at build time (compile-and-mine).");
        }
        else
        {
            foreach (string network in CoinSpec.NetworkOrder)
            {
                if (result.Genesis.TryGetValue(network, out var g))
                {
                    Console.WriteLine($"  {network,-8} genesis {g.BlockHashHex} (nonce {g.Nonce})");
                }
            }
        }

        Console.WriteLine($"  {result.Files.Count} files written.");
        return 0;
    }

    private static int CmdValidate(string[] args)
    {
        string? recipe = GetOption(args, "--recipe");
        if (recipe is null)
        {
            return Fail("validate requires --recipe <f>");
        }

        CoinSpec spec = RecipeLoader.Load(recipe);
        IReadOnlyList<Diagnostic> issues = RecipeValidator.Validate(spec);
        if (issues.Count == 0)
        {
            Console.WriteLine($"OK: {spec.Identity.Name} recipe is valid.");
            return 0;
        }

        foreach (Diagnostic d in issues)
        {
            Console.Error.WriteLine(d.ToString());
        }

        return 1;
    }

    private static int CmdAlgos()
    {
        var catalogue = new AlgorithmCatalogue();
        Console.WriteLine("Algorithms:");
        foreach (var d in catalogue.Descriptors)
        {
            Console.WriteLine($"  {d.Id,-10} {d.Class,-13} {d.DisplayName}");
        }

        return 0;
    }

    private static int CmdAddressPrefix(string[] args)
    {
        if (args.Length < 2 || args[1].Length != 1)
        {
            return Fail("address-prefix requires a single leading character, e.g. `address-prefix M`");
        }

        char want = args[1][0];
        AddressPrefixSolver.Solution s = AddressPrefixSolver.Solve(want);
        if (!s.Found)
        {
            Console.WriteLine($"No chain-wide address can start with '{want}'.");
            Console.WriteLine("Only the FIRST character is a chain parameter (set by the base58 version byte);");
            Console.WriteLine("'0', 'O', 'I', 'l' are not in the base58 alphabet, and some characters only occur");
            Console.WriteLine("as unstable boundary cases. A multi-character prefix like \"M00n\" is a per-address");
            Console.WriteLine("wallet vanity grind, not a chain setting.");
            return 1;
        }

        string sample = Base58Check.Encode(s.VersionByte, new byte[20]);
        Console.WriteLine($"Leading '{want}'  ->  base58 version byte {s.VersionByte} (0x{s.VersionByte:x2})");
        Console.WriteLine($"  set as pubkeyAddressPrefix / scriptAddressPrefix in the recipe network(s).");
        Console.WriteLine($"  example address (zero hash): {sample}");
        return 0;
    }

    private static int CmdUpdate(string[] args)
    {
        string? recipe = GetOption(args, "--recipe");
        string? newBase = GetOption(args, "--base");
        string? outPath = GetOption(args, "--out");
        if (recipe is null || newBase is null || outPath is null)
        {
            return Fail("update requires --recipe <f> --base <new-upstream-tree> --out <dir> [--prev-base <dir>] [--patchset <f>]");
        }

        CoinSpec spec = RecipeLoader.Load(recipe);
        var updater = new CoinUpdater(BuildPipeline());
        UpdateOutcome o = updater.Update(spec, newBase, outPath, GetOption(args, "--prev-base"));

        Console.WriteLine($"{spec.Identity.Name}: {o.Status}");
        foreach (string f in o.UpstreamChangedFiles)
        {
            Console.WriteLine($"  upstream changed: {f}");
        }

        string? patchOut = GetOption(args, "--patchset");
        if (patchOut is not null && o.Producible)
        {
            File.WriteAllText(patchOut, o.Patch);
            Console.WriteLine($"  patch set written to {patchOut} ({o.Patch.Length} bytes).");
        }

        if (!o.Producible)
        {
            foreach (string d in o.Diagnostics)
            {
                Console.Error.WriteLine("  " + d);
            }
        }

        // 0 = produced (Updated/UpToDate); 3 = blocked on upstream; 1 = other failure.
        return o.Status switch
        {
            UpdateStatus.Updated or UpdateStatus.UpToDate => 0,
            UpdateStatus.BlockedOnUpstream => 3,
            _ => 1,
        };
    }

    private static int CmdPatchset(string[] args)
    {
        string? basePath = GetOption(args, "--base");
        string? coinPath = GetOption(args, "--coin");
        string? outPath = GetOption(args, "--out");
        if (basePath is null || coinPath is null || outPath is null)
        {
            return Fail("patchset requires --base <upstream-tree> --coin <generated-tree> --out <file>");
        }

        string patch = TreePatchSet.CreateFullTree(basePath, coinPath);
        File.WriteAllText(outPath, patch);
        Console.WriteLine(patch.Length == 0
            ? "No differences between the trees."
            : $"Patch set written to {outPath} ({patch.Length} bytes).");
        return 0;
    }

    private static int CmdApply(string[] args)
    {
        string? patchFile = GetOption(args, "--patch");
        string? onto = GetOption(args, "--onto");
        if (patchFile is null || onto is null)
        {
            return Fail("apply requires --patch <file> --onto <upstream-tree>");
        }

        ApplyResult r = PatchApplier.Apply(File.ReadAllText(patchFile), onto);
        foreach (FileApply f in r.Files)
        {
            string state = f.Applied ? "ok" : $"REJECTED ({f.Reason})";
            Console.WriteLine($"  {f.Path}: {state} [{f.HunksApplied} applied, {f.HunksRejected} rejected]");
        }

        Console.WriteLine(r.Success ? "Patch applied cleanly." : "Patch did NOT apply cleanly (blocked on upstream).");
        return r.Success ? 0 : 3;
    }

    /// <summary>Builds the standard generation pipeline (all registered coin generators).</summary>
    private static GenerationPipeline BuildPipeline()
    {
        ICoinGenerator[] generators =
        [
            new BitcoinPowGenerator(),
            new NamecoinPowGenerator(),
            new GroestlcoinPowGenerator(),
            new LitecoinPowGenerator(),
            new MonacoinPowGenerator(),
            new DigiBytePowGenerator(),
            new DogecoinPowGenerator(),
            new FlorincoinPowGenerator(),
            new VertcoinPowGenerator(),
            new FeathercoinPowGenerator(),
            new PepecoinPowGenerator(),
            new VergePowGenerator(),
            new MyriadcoinPowGenerator(),
            new EcashPowGenerator(),
            new BitcoinGoldPowGenerator(),
            new KomodoPowGenerator(),
            new DashMasternodeGenerator(),
            new SyscoinMasternodeGenerator(),
            new PivxPosGenerator(),
            new ParticlPosGenerator(),
            new PeercoinPosGenerator(),
            new RavencoinTokenGenerator(),
        ];
        return new GenerationPipeline(generators, new AlgorithmCatalogue());
    }

    /// <summary>Maps a generation's <see cref="GeneratedFile"/> list to patch entries (Added when the file is absent from the base).</summary>
    private static IReadOnlyList<PatchEntry> ToPatchEntries(IReadOnlyList<GeneratedFile> files, string baseTreeRoot) =>
        [.. files.Select(f => new PatchEntry(
            f.RelativePath,
            File.Exists(Path.Combine(baseTreeRoot, f.RelativePath.Replace('/', Path.DirectorySeparatorChar)))
                ? PatchEntryKind.Modified
                : PatchEntryKind.Added))];

    private static string? GetOption(string[] args, string name)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], name, StringComparison.Ordinal))
            {
                return args[i + 1];
            }
        }

        return null;
    }

    private static int Fail(string message)
    {
        Console.Error.WriteLine("error: " + message);
        return 2;
    }

    private static int Usage()
    {
        Console.WriteLine("""
            forge — a from-scratch coin foundry

            Usage:
              forge new --recipe <recipe.json> --base <source-tree> --out <dir> [--patchset <file>]
              forge update --recipe <recipe.json> --base <new-upstream-tree> --out <dir> [--prev-base <dir>] [--patchset <file>]
              forge patchset --base <upstream-tree> --coin <generated-tree> --out <file>
              forge apply --patch <file> --onto <upstream-tree>
              forge validate --recipe <recipe.json>
              forge algos
              forge address-prefix <char>   (e.g. M — solves the base58 version byte)
            """);
        return 0;
    }
}
