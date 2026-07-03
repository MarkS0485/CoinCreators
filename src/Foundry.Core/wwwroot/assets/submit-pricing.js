// submit-pricing.js  -  LIVE price estimate for the coin Submit form.
//
// Display-only running estimate (the server stays authoritative at checkout). Mirrors the per-BLOCK
// pricing model: the GBP25 base, plus a flat GBP5 for EACH paid "block" the customer changes from the
// base defaults  -  Economics (step 4), Difficulty (5), Checkpointing (6) and Networks/Rewards (8).
// Changing many fields inside one block still costs a single GBP5 for that block. Steps 1-3 (Base,
// Branding, Genesis key) are free. The Updates step (7) adds the chosen maintenance cadence
// (Weekly/Daily) as a yearly line. Demo / Free Sample zeroes everything (struck through).
//
// No prices are hardcoded here  -  they come from the #pricing-data blob the server emits.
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
        return; // Malformed blob  -  leave the static panel as rendered.
    }

    var basePrice = typeof pricing.basePriceGbp === "number" ? pricing.basePriceGbp : 0;
    // Flat GBP5 per CHANGED BLOCK (mirrors Pricing.ModificationGroupGbp).
    var modificationGroupGbp = typeof pricing.modificationGroupGbp === "number" ? pricing.modificationGroupGbp : 5;
    var demoTierValue = pricing.demoTierValue || "Demo";
    // GBP per unsafe (out-of-safe-range) knob value  -  paid tiers only (mirrors Pricing.UnsafeOverrideGbp).
    var unsafeOverride = typeof pricing.unsafeOverrideGbp === "number" ? pricing.unsafeOverrideGbp : 10;
    // Updates (step 7) cadence  -  yearly fees (Monthly is included / GBP0).
    var maintenanceWeeklyGbp = typeof pricing.maintenanceWeeklyGbp === "number" ? pricing.maintenanceWeeklyGbp : 0;
    var maintenanceDailyGbp = typeof pricing.maintenanceDailyGbp === "number" ? pricing.maintenanceDailyGbp : 0;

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
    // Updates / maintenance line (only shown when a paid cadence is chosen).
    var elUpdatesRow = document.getElementById("pricing-updates-row");
    var elUpdates = document.getElementById("pricing-updates");
    // Figures that get struck through in demo mode.
    var strikeTargets = panel.querySelectorAll("[data-strike]");

    var tierControl = form.querySelector("[name='Tier']");

    // ---- The four PAID blocks and the field-name prefixes that belong to each ----
    // Steps 1-3 (Base, Branding, Genesis key) are FREE, so their fields are never watched. Each
    // block is a flat GBP5 if ANY of its fields differs from the base default, no matter how many.
    var PAID_BLOCKS = [
        { key: "Economics", prefixes: ["Economics.", "Masternode."] },
        { key: "Difficulty", prefixes: ["Difficulty."] },
        { key: "Checkpointing", prefixes: ["Checkpointing."] },
        { key: "Networks & rewards", prefixes: ["Networks.", "Rewards."] }
    ];

    function blockFor(name) {
        for (var b = 0; b < PAID_BLOCKS.length; b++) {
            var pref = PAID_BLOCKS[b].prefixes;
            for (var i = 0; i < pref.length; i++) {
                if (name.indexOf(pref[i]) === 0) { return PAID_BLOCKS[b].key; }
            }
        }
        return null;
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

    // Collect every field belonging to a paid block, snapshotting its initial (server-rendered)
    // baseline = the base default. A block "changed" when any of its fields later differs from this.
    var watched = [];
    (function collect() {
        var controls = form.querySelectorAll("input, select, textarea");
        for (var i = 0; i < controls.length; i++) {
            var el = controls[i];
            var name = el.getAttribute("name");
            // Skip unnamed, read-only, and the antiforgery + MVC hidden bool shadow inputs.
            if (!name || el.readOnly || el.type === "hidden") { continue; }
            var key = blockFor(name);
            if (key) { watched.push({ el: el, key: key, baseline: currentValue(el) }); }
        }
    })();

    // ---- Pricing helpers (mirror Models/Pricing + PricingService) ----------
    function gbp(amount) {
        var n = Number(amount) || 0;
        var whole = Math.round(n) === n;
        return "GBP" + n.toLocaleString(undefined, {
            minimumFractionDigits: whole ? 0 : 2,
            maximumFractionDigits: 2
        });
    }

    // How many of the four paid blocks have ANY changed (enabled) field. A field gated out
    // (disabled by policy-gating, e.g. the masternode split on a non-masternode base) does not
    // count  -  it won't be emitted.
    function changedBlocks() {
        var changed = {};
        for (var i = 0; i < watched.length; i++) {
            var w = watched[i];
            if (w.el.disabled) { continue; }
            if (currentValue(w.el) !== w.baseline) { changed[w.key] = true; }
        }
        return Object.keys(changed).length;
    }

    function isDemo() {
        if (!tierControl) { return false; }
        return normalise(tierControl.value) === normalise(demoTierValue);
    }

    // The chosen Updates cadence (step 7). Monthly / None are free; Weekly / Daily are yearly fees.
    function maintenanceCost() {
        var r = form.querySelector("[name='MaintenancePlan']:checked");
        if (!r) { return 0; }
        if (r.value === "Weekly") { return maintenanceWeeklyGbp; }
        if (r.value === "Daily") { return maintenanceDailyGbp; }
        return 0;
    }

    // Count the visible, capable, ENABLED numeric knobs currently holding an unsafe (out-of-safe-
    // range) value. policy-gating.js flags those inputs with data-policy-unsafe="true". The
    // reward-split percents (data-reward-split) are EXCLUDED  -  their 0-100 bound is a validation
    // warning, not a GBP10 unsafe surcharge.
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
        var blocks = changedBlocks();
        var modsGbp = blocks * modificationGroupGbp;
        var demo = isDemo();

        // Unsafe override: GBP10 each, PAID tiers only (Demo previews the badge but is not charged).
        var unsafeCount = countUnsafe();
        var unsafeGbp = demo ? 0 : unsafeOverride * unsafeCount;
        var maint = maintenanceCost();

        var total = basePrice + modsGbp + unsafeGbp + maint;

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
            elUnsafeLabel.textContent = "Unsafe value override (" + gbp(unsafeOverride) + " x " +
                unsafeCount + ")";
        }

        // Updates (maintenance) line: only when a paid cadence (Weekly/Daily) is chosen.
        if (elUpdatesRow) {
            elUpdatesRow.classList.toggle("hidden", maint <= 0);
        }
        if (elUpdates) {
            elUpdates.textContent = gbp(maint);
        }

        if (elModCount) {
            elModCount.textContent = blocks === 1 ? "1 block changed" : blocks + " blocks changed";
        }
        if (elTierNote) {
            if (blocks <= 0) {
                elTierNote.textContent = "No changes yet  -  a straight clone is the " + gbp(basePrice) + " base.";
            } else {
                elTierNote.textContent = blocks + " of 4 paid blocks changed  -  " + gbp(modificationGroupGbp) + " each.";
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

    // Recompute on every relevant input/change. Listening at the form level covers every control
    // including the Tier select, the MaintenancePlan radios and all watched recipe fields.
    form.addEventListener("input", render);
    form.addEventListener("change", render);
    // policy-gating.js fires this after every gating pass (base change, capability changes, unsafe
    // re-evaluation) so the estimate reflects the freshly gated state and unsafe flags.
    form.addEventListener("policy:changed", render);

    render();
})();
