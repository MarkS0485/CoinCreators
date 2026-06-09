# CoinCreators — open questions for the product/pricing/policy pass

Mark: edit answers inline under each **A:**. Where I've written an **Assumption**, I'll proceed
with that default unless you change it. Tick/strike or just type — I check this file periodically.

_Last updated by Claude: 2026-06-09 (from your CoinCreators spec message)._

---

## Pricing & tokens
1. **Token price** is now "flat £20 each". Does this **supersede** the earlier tiered pricing
   (£15/13/11/9) and the "all 3 options" (flat/volume/wholesale)? i.e. one flat £20, no volume
   discount?
   - Assumption: **Yes — flat £20/token, no tiers.**
   - A: 20 at the low end, cheaper with volume etc, that the "base"

2. **Min 10 / max 120 tokens.** Is that per single purchase *order*, and is 120 also a cap on the
   account's *held balance*, or only per purchase (they can buy 10–120 repeatedly)?
   - Assumption: **10–120 per purchase order; no separate balance cap** (they can top up again).
   - A: Yes per order

3. **"30% off at checkout for all other products, billed to the nearest token."** How do white-label
   customers pay for non-token products (custom coins, code packs, maintenance)?
   - (a) Pay **in tokens**: price = (product £ × 0.70) ÷ £20, **rounded to nearest whole token**,
     deducted from their token balance; or
   - (b) Pay **cash/crypto** with 30% off, and "nearest token" just means the £ amount is rounded to
     the nearest £20 increment; or
   - (c) something else.
   - Assumption: **(a) — other products are billed in whole tokens at 30% off, deducted from balance.**
   - A: round down when appropriate, always favor rounding down, but minor rounding UP like .85 to the nearest is fine so long as were explicit about it, we round down under that. 

4. Earlier retail maintenance was Monthly (included) / Weekly £100yr / Daily £400yr. Do those
   **stay as-is**, and are they the same as the GitHub rebuild cadence (daily/weekly/monthly)?
   - Assumption: **Yes — unchanged; the cadence = the maintenance tier.**
   - A: Monthly maintance / refresh builds are included yes

## White-label
5. **Rate limit "no more than 3 builds per 12 hours"** — per reseller account? And "priority
   processing in the next available build slot" — should white-label builds **jump ahead** of
   retail builds in the queue?
   - Assumption: **3 builds / rolling 12h per reseller; white-label jumps the queue ahead of retail.**
   - A:yes que jumping. 3 builds per 12 hours per token holder. (the server can do 120 builds per day)

6. **White-label discount is now 30%** (was 25%). Confirm 30% is the number to ship.
   - Assumption: **30%.**
   - A: 30%, it dont matter really not many people will use mine let alone become a whitelabel

## Custom coin builds (£1000)
7. Is **£1000** the price for **wallet-only**, with **full suite** costing more — or is £1000 the
   price for both flavours (the flavour just changes what's delivered)?
   - Assumption: **£1000 = wallet-only; full suite = £1000 + the optional code-pack items priced
     separately** (see Q8). Please give the full-suite price if it's a fixed number instead.
   - A:£1000 with wallet 90 days, £2000 with all other software, 90 days wallet, annual software

8. The **optional full code pack** (web wallet, exchange, masternode/stake pool, "a few other
   items"). Do the earlier "additional software" prices apply (Web Wallet £50/£75, Masternode
   £100/£350, Exchange £500/£1500, Polymarket £500/£1500), or do custom-build customers get
   different/bundled pricing? What are the "few other items"?
   - Assumption: **Same additional-software prices apply as add-ons to a custom build.**
   - A:yes they still apply, you may increase my white label base prices though if you thin appropriate

9. **"Dev hours for base features"** — how many dev hours are included in the £1000, and is that a
   number we display, or just internal? The £1000 includes **3 bug-fix updates over 90 days** —
   confirmed.
   - Assumption: **Don't display a specific hour count; describe it as "included feature-dev time";
     3 bug-fix updates at 30/60/90 days.** Give an hours figure if you want it shown.
   - A: A bug fix session is just that 8 hours of murdering bugs, you get 1 day a month of that for just your coin, and then you get fresh code and builds

## Failure, refunds, support tickets
10. Failed combination → 3 options via 2 paths: (i) retry with different settings [self-serve],
    (ii) ticket to ask if/when it'll be available, (iii) ticket for a refund. Do you want a
    **built-in support-ticket system** (tickets table + customer UI + admin queue), or route
    tickets to **email / GitHub issues**?
    - Assumption: **Build a lightweight in-app ticket system** (customer raise + admin respond),
      emailing notifications via the existing MailKit. 
    - A: yes

11. **Refunds** are crypto. Should refunds be **manual/admin-approved** (admin marks a ticket
    refunded, sends BTC/LTC out-of-band) — the site holds no wallet so it can't send — or do you
    want the site to record a refund owed and you pay it manually?
    - Assumption: **Manual: admin approves a refund on the ticket; payout is done by you off-site;
      the site just records it + frees/voids the order.** (Server holds no keys, so it cannot send.)
    - A: Yes, and this is critical prices might be shown in GBP for refrence, but its a crypto trade, your refund is the same crypto amount you paid, fiat prices will vary

12. On a **failed build**, should the charge be **fully released** automatically (token refunded to
    balance / retail order not captured) so "try again free" is real, before any ticket?
    - Assumption: **Yes — a Failed build never consumes a token / never finalises a retail charge;
      the customer retries free. Tickets are only for availability questions or giving up (refund).**
    - A: yeah pritty much

## Delivery & GitHub
13. **Compiled wallets** (Windows CLI/Qt, Linux GUI/Qt, macOS) are promised. Today the site builds
    & delivers **source**. Compilation is the heavy CI/Norway-box job. For the RC, how should the
    site deliver binaries?
    - (a) Website hosts the compiled wallet downloads (CI produces them, uploaded to the site); or
    - (b) Delivery is **via the private GitHub repo / Releases** and the site just shows
      "ready + repo access instructions"; or (c) both.
    - Assumption: **(b) for now — site shows readiness + GitHub access instructions + the source zip
      it already produces; compiled-binary hosting is a follow-up once CI publishes them.**
    - A:it should be able to do them on the box the websites on (slow sure but workable), and SSH support for a build box, if the backlogs get big i can throw 128 cores at it, -j 128 is always fun.

14. **GitHub provisioning** — should the website **automate** creating the customer's private repo
    (branches: original-coinbase + changelog) and granting them access via the GitHub API, or is
    that a **manual ops step** you do, with the site just storing the repo URL / access status?
    - Assumption: **Manual/ops for now; the site stores the repo URL + access-granted flag per order
      and shows the customer instructions.** (Full GitHub-API automation = later.)
    - A:the coins will be stored in my org account, ORDERNUMBER-COINNAME for repo, private obviously, but they can be granted access to it

15. The **automated rebuild/update cycle** (pull original settings + updated codebase, rebuild,
    push if chain accepted) — is that driven by the **existing daily build engine / Norway box**
    (outside this website), with the website just reflecting status? Or do you want the website's
    in-app BuildWorker to run the recurring rebuilds too?
    - Assumption: **External engine owns recurring rebuilds; the website reflects status + entitlement.**
    - A: Its an external engine

## Scope / sequencing
16. Of all the above, what do you want **first**? My proposed order: (1) pricing + failure/token
    correctness, (2) all the marketing/Terms/FAQ copy from your spec, (3) custom-coin £1000 flow,
    (4) tickets + refunds, (5) white-label rate-limit/min-max/priority + token-billing, (6) GitHub
    + compiled-binary delivery polish. Reorder if you like.
    - A: All of the above
