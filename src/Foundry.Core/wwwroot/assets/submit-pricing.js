// submit-pricing.js — LIVE price estimate for the coin Submit form.
//
// The server stays authoritative at checkout; this is a DISPLAY-ONLY running estimate so a
// customer can see what their build would cost as they change options ("coins can get expensive
// with many changes"). It reads the real pricing constants emitted by the server into the
// #pricing-data JSON blob (NO prices are hardcoded here) and mirrors PricingService:
//
//   * Base build price is £0; the cost is driven entirely by the number of MODIFICATIONS.
//   * Modifications are priced by TIER on the COUNT of changed fields, not additively:
//       1 -> tier[0].gbp, 2 -> tier[1].gbp, 3 -> tier[2].gbp, 4+ -> last tier ("4 or more").
//     (See Models/Pricing.ModificationTiers + PricingService.ModificationTierFor.)
//   * Demo / free tier zeroes the charge (PricingService.CoreWalletGbp: Demo => £0). We then
//     STRIKE THROUGH the figures so the user sees what it WOULD cost but it is free.
//
// ASSUMPTION (documented, since the Submit form has no explicit "modification count" — that is
// entered later at checkout): we DERIVE the modification count client-side as the number of
// PRICED recipe fields whose CURRENT value differs from the value the server rendered initially
// (the "native spec" baseline). The priced fields are the spec-tuning controls (Networks,
// Economics, Difficulty, Rewards, Checkpointing, Branding overrides, genesis reward, genesis
// message/pubkey) — NOT the always-required identity (name/ticker) or the auto-derived,
// read-only coin-type fields. This is the most faithful mirror of "number of modifications from
// a native spec" available on this page; the server remains the source of truth at checkout.
(function () {
    "use strict";

    var dataEl = document.getElementById("pricing-data");
    var panel = document.getElementById("submit-pricing");
    var form = document.getElementById("submit-form");
    if (!dataEl || !panel || !form) { return; }

    var pricing;
    try {
        pricing = JSON.parse(dataEl.textContent || "{}");
    } catch (e) {
        return; // Malformed blob — leave the static panel as rendered.
    }

    var tiers = Array.isArray(pricing.modificationTiers) ? pricing.modificationTiers : [];
    var basePrice = typeof pricing.basePriceGbp === "number" ? pricing.basePriceGbp : 0;
    var demoTierValue = pricing.demoTierValue || "Demo";
    // £ per unsafe (out-of-safe-range) knob value — paid tiers only (mirrors Pricing.UnsafeOverrideGbp).
    var unsafeOverride = typeof pricing.unsafeOverrideGbp === "number" ? pricing.unsafeOverrideGbp : 10;

    // ---- Elements we update ------------------------------------------------
    var elBase = document.getElementById("pricing-base");
    var elMods = document.getElementById("pricing-mods");
    var elTotal = document.getElementById("pricing-total");
    var elModCount = document.getElementById("pricing-mod-count");
    var elFreeBadge = document.getElementById("pricing-free-badge");
    var elTierNote = document.getElementById("pricing-tier-note");
    // Unsafe-override line (added by policy-gating; only shown when count > 0).
    var elUnsafeRow = document.getElementById("pricing-unsafe-row");
    var elUnsafe = document.getElementById("pricing-unsafe");
    var elUnsafeLabel = document.getElementById("pricing-unsafe-label");
    // Figures that get struck through in demo mode.
    var strikeTargets = panel.querySelectorAll("[data-strike]");

    var tierControl = form.querySelector("[name='Tier']");

    // ---- Which posted fields count as a priced "modification" --------------
    // Matched against each control's `name` (the MVC binding path). These are the spec-tuning
    // sections; identity + the read-only auto-derived coin-type fields are intentionally excluded.
    var PRICED_NAME_PREFIXES = [
        "Networks.",
        "Economics.",
        "Difficulty.",
        "Rewards.",
        "Checkpointing.",
        "Branding.",
        "Masternode.",
        "GenesisRewardSatoshis",
        "Identity.PszTimestamp",
        "Identity.GenesisPubKeyHex"
    ];

    function isPriced(el) {
        var name = el.getAttribute("name");
        if (!name) { return false; }
        // Skip read-only controls (e.g. the derived coin-type fields). We do NOT skip disabled here:
        // policy-gating toggles disabled as the base/family changes, so a field that is disabled at
        // load (e.g. the masternode split on a PoW base) may become editable later. We keep it in the
        // watch set and instead skip currently-disabled fields when COUNTING (see countModifications).
        if (el.readOnly) { return false; }
        // Skip the antiforgery + MVC hidden bool shadow inputs that pair with checkboxes.
        if (el.type === "hidden") { return false; }
        for (var i = 0; i < PRICED_NAME_PREFIXES.length; i++) {
            if (name.indexOf(PRICED_NAME_PREFIXES[i]) === 0) { return true; }
        }
        return false;
    }

    function normalise(value) {
        return (value == null ? "" : String(value)).trim();
    }

    function currentValue(el) {
        if (el.type === "checkbox") {
            return el.checked ? "true" : "false";
        }
        return normalise(el.value);
    }

    // Collect the priced fields and snapshot their initial (server-rendered) baseline = the
    // "native spec". A field counts as a modification when it later differs from this baseline.
    var watched = [];
    (function collect() {
        var controls = form.querySelectorAll("input, select, textarea");
        for (var i = 0; i < controls.length; i++) {
            var el = controls[i];
            if (isPriced(el)) {
                watched.push({ el: el, baseline: currentValue(el) });
            }
        }
    })();

    // ---- Pricing helpers (mirror Models/Pricing + PricingService) ----------
    function gbp(amount) {
        // Mirror Pricing.Gbp: whole pounds with thousands separators, no decimals when whole.
        var n = Number(amount) || 0;
        var whole = Math.round(n) === n;
        return "£" + n.toLocaleString(undefined, {
            minimumFractionDigits: whole ? 0 : 2,
            maximumFractionDigits: 2
        });
    }

    function countModifications() {
        var count = 0;
        for (var i = 0; i < watched.length; i++) {
            var el = watched[i].el;
            // A field gated out (disabled by policy-gating, e.g. a non-capable knob or the masternode
            // split on a non-masternode base) does not count as a modification — it won't be emitted.
            if (el.disabled) { continue; }
            if (currentValue(el) !== watched[i].baseline) { count++; }
        }
        return count;
    }

    // Resolve the tier GBP for a modification count (mirrors ModificationTierFor: 1..3 exact,
    // 4+ -> last tier). 0 modifications => £0 (no priced change yet).
    function modificationsCost(count) {
        if (count <= 0 || tiers.length === 0) { return 0; }
        var exact = null;
        for (var i = 0; i < tiers.length; i++) {
            if (tiers[i].modifications === count) { exact = tiers[i]; break; }
        }
        var tier = exact || tiers[tiers.length - 1];
        return Number(tier.gbp) || 0;
    }

    function isDemo() {
        if (!tierControl) { return false; }
        return normalise(tierControl.value) === normalise(demoTierValue);
    }

    // Count the visible, capable, ENABLED numeric knobs currently holding an unsafe (out-of-safe-
    // range) value. policy-gating.js flags those inputs with data-policy-unsafe="true". The
    // reward-split percents (data-reward-split) are EXCLUDED — their 0–100 bound is a validation
    // warning, not a £10 unsafe surcharge.
    function countUnsafe() {
        var count = 0;
        var flagged = form.querySelectorAll('[data-policy-unsafe="true"]');
        for (var i = 0; i < flagged.length; i++) {
            var el = flagged[i];
            if (el.disabled) { continue; }
            if (el.hasAttribute("data-reward-split")) { continue; }
            var wrapper = el.closest("[data-policy-key]");
            if (wrapper && wrapper.classList.contains("hidden")) { continue; }
            count++;
        }
        return count;
    }

    function render() {
        var count = countModifications();
        var modsGbp = modificationsCost(count);
        var demo = isDemo();

        // Unsafe override: £10 each, PAID tiers only (Demo previews the badge but is not charged).
        var unsafeCount = countUnsafe();
        var unsafeGbp = demo ? 0 : unsafeOverride * unsafeCount;

        var total = basePrice + modsGbp + unsafeGbp;

        if (elBase) { elBase.textContent = gbp(basePrice); }
        if (elMods) { elMods.textContent = gbp(modsGbp); }
        if (elTotal) { elTotal.textContent = gbp(total); }

        // Unsafe-override line: show whenever at least one unsafe value is present (even on Demo,
        // where it shows the would-be charge struck through, matching the other figures).
        if (elUnsafeRow) {
            elUnsafeRow.classList.toggle("hidden", unsafeCount <= 0);
        }
        if (elUnsafe) {
            elUnsafe.textContent = gbp(demo ? unsafeOverride * unsafeCount : unsafeGbp);
        }
        if (elUnsafeLabel) {
            elUnsafeLabel.textContent = "Unsafe value override (" + gbp(unsafeOverride) + " × " +
                unsafeCount + ")";
        }

        if (elModCount) {
            elModCount.textContent = count === 1 ? "1 change" : count + " changes";
        }
        if (elTierNote) {
            if (count <= 0) {
                elTierNote.textContent = "No changes yet — defaults are free to apply.";
            } else if (count >= 4) {
                elTierNote.textContent = "4 or more changes — top modification tier.";
            } else {
                elTierNote.textContent = count + " modification" + (count === 1 ? "" : "s") + " from the base spec.";
            }
        }

        // Demo/free: strike through the would-be figures and surface the "Free" indicator.
        strikeTargets.forEach(function (node) {
            node.classList.toggle("line-through", demo);
            node.classList.toggle("opacity-60", demo);
        });
        if (elFreeBadge) {
            elFreeBadge.classList.toggle("hidden", !demo);
        }
        panel.setAttribute("data-demo", demo ? "true" : "false");
    }

    // Recompute on every relevant input/change. Listening at the form level covers every
    // control including the Tier select and all watched recipe fields.
    form.addEventListener("input", render);
    form.addEventListener("change", render);
    // policy-gating.js fires this after every gating pass (base change, capability changes, unsafe
    // re-evaluation) so the estimate reflects the freshly gated state and unsafe flags.
    form.addEventListener("policy:changed", render);

    render();
})();
