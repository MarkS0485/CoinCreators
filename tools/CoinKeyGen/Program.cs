using System.Globalization;
using System.Text;
using System.Text.Json;
using NBitcoin;
using NBitcoin.Altcoins;

namespace CoinKeyGen;

/// <summary>
/// Standalone key-generation tool for the CoinCreatorsWebsite payment pool.
///
/// Generates mainnet P2WPKH (native SegWit / bech32) receive addresses and their
/// corresponding private keys for Bitcoin and Litecoin using NBitcoin's secure RNG.
///
/// PRIVATE keys are written OUTSIDE any git repo (default D:\Claude\_wallet-keys).
/// Only the public address JSON is intended to be consumed by the website later.
/// </summary>
internal static class Program
{
    private sealed record CoinSpec(string Name, string FilePrefix, Network Network, string ExpectedPrefix);

    private static int Main(string[] args)
    {
        int count = 200;
        string outDir = @"D:\Claude\_wallet-keys";

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--count":
                    if (i + 1 >= args.Length || !int.TryParse(args[i + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out count) || count <= 0)
                    {
                        Console.Error.WriteLine("error: --count requires a positive integer");
                        return 1;
                    }
                    i++;
                    break;
                case "--out":
                    if (i + 1 >= args.Length)
                    {
                        Console.Error.WriteLine("error: --out requires a directory path");
                        return 1;
                    }
                    outDir = args[i + 1];
                    i++;
                    break;
                default:
                    Console.Error.WriteLine($"error: unknown argument '{args[i]}'");
                    Console.Error.WriteLine("usage: CoinKeyGen [--count N] [--out <dir>]");
                    return 1;
            }
        }

        var coins = new[]
        {
            new CoinSpec("Bitcoin", "bitcoin", Network.Main, "bc1"),
            new CoinSpec("Litecoin", "litecoin", Litecoin.Instance.Mainnet, "ltc1"),
        };

        Directory.CreateDirectory(outDir);

        Console.WriteLine($"CoinKeyGen — generating {count} P2WPKH keypairs per coin");
        Console.WriteLine($"Output directory: {outDir}");
        Console.WriteLine();

        var summaries = new List<(CoinSpec Coin, string FirstAddress, string CsvPath, string JsonPath)>();
        bool allVerified = true;

        foreach (var coin in coins)
        {
            var rows = new List<(int Index, string Address, string Wif, string PrivKeyHex)>(count);
            var addresses = new List<string>(count);

            for (int idx = 0; idx < count; idx++)
            {
                // Secure random secp256k1 private key via NBitcoin's RandomUtils RNG.
                var key = new Key();
                BitcoinSecret secret = key.GetBitcoinSecret(coin.Network);
                BitcoinAddress address = key.PubKey.GetAddress(ScriptPubKeyType.Segwit, coin.Network);

                string addr = address.ToString();
                string wif = secret.ToWif();
                string privHex = Convert.ToHexString(key.ToBytes()).ToLowerInvariant();

                rows.Add((idx, addr, wif, privHex));
                addresses.Add(addr);
            }

            // ---- write SECRET csv ----
            string csvPath = Path.Combine(outDir, $"{coin.FilePrefix}-keys.csv");
            var csv = new StringBuilder();
            csv.AppendLine("index,address,wif,privkey_hex");
            foreach (var r in rows)
            {
                csv.Append(r.Index.ToString(CultureInfo.InvariantCulture)).Append(',')
                   .Append(r.Address).Append(',')
                   .Append(r.Wif).Append(',')
                   .Append(r.PrivKeyHex).Append('\n');
            }
            File.WriteAllText(csvPath, csv.ToString(), new UTF8Encoding(false));

            // ---- write PUBLIC addresses json ----
            string jsonPath = Path.Combine(outDir, $"{coin.FilePrefix}-addresses.json");
            string json = JsonSerializer.Serialize(addresses, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(jsonPath, json, new UTF8Encoding(false));

            // ---- verification: prefix + count + round-trip on a sample ----
            bool coinVerified = true;
            string failReason = "";

            if (rows.Count != count)
            {
                coinVerified = false;
                failReason = $"row count {rows.Count} != {count}";
            }

            // every address must have the expected prefix
            foreach (var r in rows)
            {
                if (!r.Address.StartsWith(coin.ExpectedPrefix, StringComparison.Ordinal))
                {
                    coinVerified = false;
                    failReason = $"address '{r.Address}' lacks prefix '{coin.ExpectedPrefix}'";
                    break;
                }
            }

            // round-trip a representative sample: parse WIF -> re-derive P2WPKH -> must match
            if (coinVerified)
            {
                var sampleIndices = SampleIndices(rows.Count, Math.Min(25, rows.Count));
                foreach (int si in sampleIndices)
                {
                    var r = rows[si];
                    var parsedSecret = new BitcoinSecret(r.Wif, coin.Network);
                    string rederived = parsedSecret.PrivateKey.PubKey
                        .GetAddress(ScriptPubKeyType.Segwit, coin.Network).ToString();
                    if (!string.Equals(rederived, r.Address, StringComparison.Ordinal))
                    {
                        coinVerified = false;
                        failReason = $"round-trip mismatch at index {r.Index}: {rederived} != {r.Address}";
                        break;
                    }

                    // also confirm hex private key round-trips to the same key
                    var keyFromHex = new Key(Convert.FromHexString(r.PrivKeyHex));
                    if (!string.Equals(keyFromHex.GetBitcoinSecret(coin.Network).ToWif(), r.Wif, StringComparison.Ordinal))
                    {
                        coinVerified = false;
                        failReason = $"hex<->wif mismatch at index {r.Index}";
                        break;
                    }
                }
            }

            allVerified &= coinVerified;

            Console.WriteLine($"[{coin.Name}]");
            Console.WriteLine($"  generated : {rows.Count}");
            Console.WriteLine($"  csv       : {csvPath}");
            Console.WriteLine($"  json      : {jsonPath}");
            Console.WriteLine($"  first addr: {rows[0].Address}");
            Console.WriteLine($"  verify    : {(coinVerified ? "PASS (prefix + count + WIF/hex round-trip)" : "FAIL — " + failReason)}");
            Console.WriteLine();

            summaries.Add((coin, rows[0].Address, csvPath, jsonPath));
        }

        // ---- combined sensitive readme ----
        string readmePath = Path.Combine(outDir, "README-SENSITIVE.txt");
        var readme = new StringBuilder();
        readme.AppendLine("=================================================================");
        readme.AppendLine(" CoinCreatorsWebsite payment pool — LIVE PRIVATE KEYS");
        readme.AppendLine("=================================================================");
        readme.AppendLine();
        readme.AppendLine($"Generated (UTC): {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss}Z");
        readme.AppendLine($"Keys per coin  : {count}");
        readme.AppendLine($"Address type   : mainnet P2WPKH (native SegWit / bech32)");
        readme.AppendLine();
        readme.AppendLine("WARNING — THESE ARE REAL PRIVATE KEYS THAT CONTROL REAL FUNDS.");
        readme.AppendLine();
        readme.AppendLine("  * The *-keys.csv files contain WIF + hex private keys. Anyone");
        readme.AppendLine("    who reads them can spend any funds received to these addresses.");
        readme.AppendLine("  * This directory is OUTSIDE all git repositories. It must NEVER");
        readme.AppendLine("    be committed, pushed, emailed, or synced to any cloud service.");
        readme.AppendLine("  * MOVE these files to secure cold storage (offline / encrypted)");
        readme.AppendLine("    and remove them from this disk once secured.");
        readme.AppendLine("  * Only the *-addresses.json files (public addresses, no secrets)");
        readme.AppendLine("    should ever be copied into the website configuration.");
        readme.AppendLine();
        readme.AppendLine("Files in this directory:");
        foreach (var s in summaries)
        {
            readme.AppendLine($"  {Path.GetFileName(s.CsvPath)}    SECRET — WIF + hex private keys");
            readme.AppendLine($"  {Path.GetFileName(s.JsonPath)}   public addresses only (safe for the app)");
        }
        readme.AppendLine($"  {Path.GetFileName(readmePath)}");
        File.WriteAllText(readmePath, readme.ToString(), new UTF8Encoding(false));

        Console.WriteLine("Summary");
        Console.WriteLine("-------");
        foreach (var s in summaries)
        {
            Console.WriteLine($"  {s.Coin.Name,-9} count={count}  first={s.FirstAddress}");
        }
        Console.WriteLine($"  sensitive readme: {readmePath}");
        Console.WriteLine();
        Console.WriteLine($"OVERALL VERIFICATION: {(allVerified ? "PASS" : "FAIL")}");

        return allVerified ? 0 : 2;
    }

    /// <summary>Evenly-spaced sample indices across [0, total) for verification.</summary>
    private static IEnumerable<int> SampleIndices(int total, int samples)
    {
        if (samples >= total)
        {
            for (int i = 0; i < total; i++) yield return i;
            yield break;
        }
        // always include first and last, spread the rest
        var set = new SortedSet<int> { 0, total - 1 };
        double step = (double)(total - 1) / (samples - 1);
        for (int s = 0; s < samples; s++)
        {
            set.Add((int)Math.Round(s * step));
        }
        foreach (int i in set) yield return i;
    }
}
