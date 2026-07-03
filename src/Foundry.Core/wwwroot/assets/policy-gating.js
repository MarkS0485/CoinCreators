// policy-gating.js  -  capability / compatibility / safe-bound gating for the coin Submit form.
//
// Progressive enhancement only. The server (Stage 4) stays authoritative; with JS disabled the
// #policy-data blob is ignored and the form still submits. This script reads that blob (the full
// per-base policy map emitted by CoinsController.Submit  -  camelCase keys + string enums matching
// PolicyCatalog) and, on page load and whenever the Base <select> changes:
//
//   * CAPABILITY  -  for every knob key it shows/hides the matching field wrapper
//     ([data-policy-key="economics.blockTargetSpacingSeconds"], ...). Non-capable -> the wrapper is
//     hidden AND its inputs ([data-policy-input]) are disabled so nothing stale posts.
//   * SECTIONS  -  a [data-policy-card] whose every [data-policy-key] is hidden is itself hidden
//     (header included). A [data-policy-section] header inside is hidden the same way.
//   * FEATURES  -  a [data-policy-feature="rewards.lottery"] block is hidden when the feature is not
//     allowed for the base; a sibling [data-policy-feature-unavailable="rewards.lottery"] note is
//     shown with "Not available for {Base}: {reason}". When allowed, the existing experimental note
//     stays.
//   * PLANNED  -  a knob with planned===true is shown but DISABLED with a "coming soon" note.
//   * SAFE BOUNDS (Stage 3)  -  capable numeric knobs with a safe range get data-safe-min/-max and a
//     guidance hint ("safe range: 15-1200 seconds"); a value outside the range gets a " unsafe
//     value" badge + the GBP10 disclaimer. Reward-split percents [0,100] are validated softly (not a
//     GBP10 unsafe). The reward-split trio shows an inline "must sum to 100" hint.
//
// After every gating pass it fires a "policy:changed" event on the form so submit-pricing.js can
// recompute (it counts visible, capable, unsafe numeric knobs for the GBP10 override line).
(function () {
    "use strict";

    var policyEl = document.getElementById("policy-data");
    var form = document.getElementById("submit-form");
    var baseSel = document.getElementById("coinType-base");
    if (!policyEl || !form || !baseSel) { return; }

    var policyMap;
    try {
        policyMap = JSON.parse(policyEl.textContent || "{}");
    } catch (e) {
        return; // Malformed blob  -  leave the form fully visible (server still validates).
    }

    var UNSAFE_DISCLAIMER =
        "Unsafe values are allowed but cost GBP10 each and carry no guarantee of future compatibility.";

    // Case-insensitive base lookup (the map is keyed by base name).
    function policyFor(baseName) {
        if (policyMap[baseName]) { return policyMap[baseName]; }
        var lower = (baseName || "").toLowerCase();
        for (var k in policyMap) {
            if (Object.prototype.hasOwnProperty.call(policyMap, k) && k.toLowerCase() === lower) {
                return policyMap[k];
            }
        }
        return null;
    }

    function inputsOf(wrapper) {
        return wrapper.querySelectorAll("[data-policy-input]");
    }

    function setHidden(el, hidden) {
        if (!el) { return; }
        el.classList.toggle("hidden", !!hidden);
    }

    function fmtRange(min, max, unit) {
        var u = unit ? (" " + unit) : "";
        if (min != null && max != null) {
            return "safe range: " + Number(min).toLocaleString() + "-" + Number(max).toLocaleString() + u;
        }
        if (min != null) { return "safe minimum: " + Number(min).toLocaleString() + u; }
        if (max != null) { return "safe maximum: " + Number(max).toLocaleString() + u; }
        return "";
    }

    // Is a numeric value outside the inclusive [min,max]? null bound = unbounded on that side.
    function outOfRange(value, min, max) {
        if (value === "" || value == null) { return false; }
        var n = Number(value);
        if (!isFinite(n)) { return false; }
        if (min != null && n < Number(min)) { return true; }
        if (max != null && n > Number(max)) { return true; }
        return false;
    }

    // ---- Apply a knob's capability/planned/safe-range to its [data-policy-key] wrapper ----
    function applyKnob(wrapper, knob) {
        var inputs = inputsOf(wrapper);
        var safeHint = wrapper.querySelector("[data-policy-safe-hint]");
        var plannedNote = wrapper.querySelector("[data-policy-planned-note]");

        var capable = !!(knob && knob.capable);
        setHidden(wrapper, !capable);

        // Reset state each pass.
        if (plannedNote) { setHidden(plannedNote, true); }
        if (safeHint) { setHidden(safeHint, true); }

        if (!capable) {
            // Hidden: disable inputs and clear policy data so nothing stale posts / counts.
            inputs.forEach(function (el) {
                el.disabled = true;
                el.removeAttribute("data-safe-min");
                el.removeAttribute("data-safe-max");
                el.removeAttribute("data-policy-capable");
            });
            wrapper.removeAttribute("data-policy-visible");
            return;
        }

        wrapper.setAttribute("data-policy-visible", "true");

        var planned = !!knob.planned;
        inputs.forEach(function (el) {
            el.disabled = planned; // planned -> shown but not editable
            el.setAttribute("data-policy-capable", "true");
            // Safe bounds (Stage 3). null bound omitted.
            if (knob.safeMin != null) { el.setAttribute("data-safe-min", String(knob.safeMin)); }
            else { el.removeAttribute("data-safe-min"); }
            if (knob.safeMax != null) { el.setAttribute("data-safe-max", String(knob.safeMax)); }
            else { el.removeAttribute("data-safe-max"); }
        });

        if (planned && plannedNote) {
            plannedNote.textContent = "Coming soon  -  not yet supported by the engine.";
            setHidden(plannedNote, false);
        }

        // Safe-range guidance hint for numeric knobs (only when a range is defined).
        if (safeHint && (knob.safeMin != null || knob.safeMax != null)) {
            safeHint.textContent = fmtRange(knob.safeMin, knob.safeMax, knob.unit);
            setHidden(safeHint, false);
        }
    }

    // ---- Unsafe badge / disclaimer for a single capable numeric input (Stage 3) ----
    function refreshUnsafe(wrapper) {
        var input = wrapper.querySelector("[data-policy-input]");
        var note = wrapper.querySelector("[data-policy-unsafe-note]");
        if (!input || !note) { return; }
        if (input.disabled || wrapper.classList.contains("hidden")) {
            setHidden(note, true);
            input.removeAttribute("data-policy-unsafe");
            return;
        }
        var min = input.getAttribute("data-safe-min");
        var max = input.getAttribute("data-safe-max");
        var unsafe = outOfRange(input.value, min, max);
        if (unsafe) {
            input.setAttribute("data-policy-unsafe", "true");
            note.textContent = " unsafe value  -  " + UNSAFE_DISCLAIMER;
            setHidden(note, false);
        } else {
            input.removeAttribute("data-policy-unsafe");
            setHidden(note, true);
        }
    }

    // ---- Feature gating (e.g. rewards.lottery) ----
    function applyFeatures(policy, baseName) {
        var blocks = form.querySelectorAll("[data-policy-feature]");
        blocks.forEach(function (block) {
            var key = block.getAttribute("data-policy-feature");
            var feat = policy && policy.features ? policy.features[key] : null;
            var allowed = !feat || feat.allowed !== false;
            setHidden(block, !allowed);
            block.querySelectorAll("[data-policy-input]").forEach(function (el) {
                el.disabled = !allowed;
            });

            // The "not available" note lives as a sibling keyed by the same feature key.
            var note = form.querySelector('[data-policy-feature-unavailable="' + key + '"]');
            if (note) {
                if (!allowed) {
                    var reason = feat && feat.reason ? feat.reason : "not supported on this base.";
                    note.textContent = "Not available for " + baseName + ": " + reason;
                    setHidden(note, false);
                } else {
                    setHidden(note, true);
                }
            }
        });
    }

    // ---- Hide a card / section header when every knob wrapper inside is hidden ----
    function collapseEmptySections() {
        // [data-policy-section] header rows.
        form.querySelectorAll("[data-policy-section]").forEach(function (header) {
            var card = header.closest("[data-policy-card]") || header.parentElement;
            if (!card) { return; }
            var keys = card.querySelectorAll("[data-policy-key]");
            var anyVisible = false;
            keys.forEach(function (w) { if (!w.classList.contains("hidden")) { anyVisible = true; } });
            // Only hide the header when the section actually has gateable keys and none survive.
            if (keys.length > 0) { setHidden(header, !anyVisible); }
        });

        // [data-policy-card] whole-card collapse.
        form.querySelectorAll("[data-policy-card]").forEach(function (card) {
            var keys = card.querySelectorAll("[data-policy-key]");
            var features = card.querySelectorAll("[data-policy-feature]");
            if (keys.length === 0 && features.length === 0) { return; }
            var anyVisible = false;
            keys.forEach(function (w) { if (!w.classList.contains("hidden")) { anyVisible = true; } });
            features.forEach(function (f) { if (!f.classList.contains("hidden")) { anyVisible = true; } });
            setHidden(card, !anyVisible);
        });
    }

    // ---- Reward-split sum hint (soft; server validates) ----
    function refreshRewardSplit() {
        var inputs = form.querySelectorAll("[data-reward-split]");
        if (inputs.length === 0) { return; }
        var warn = form.querySelector("[data-reward-split-warning]");
        // Only meaningful when the section is visible and enabled.
        var active = false;
        var sum = 0;
        var anyValue = false;
        inputs.forEach(function (el) {
            var wrapper = el.closest("[data-policy-key]");
            if (wrapper && !wrapper.classList.contains("hidden") && !el.disabled) { active = true; }
            if (el.value !== "") { anyValue = true; sum += Number(el.value) || 0; }
        });
        if (!warn) { return; }
        if (active && anyValue && sum !== 100) {
            warn.textContent = "The miner, governance and masternode percentages add up to " + sum +
                "%  -  they must total 100%.";
            setHidden(warn, false);
        } else {
            setHidden(warn, true);
        }
    }

    function currentBase() {
        return baseSel.value || "";
    }

    function gate() {
        var baseName = currentBase();
        var policy = policyFor(baseName);
        var knobs = (policy && policy.knobs) || {};

        // 1) Capability + planned + safe bounds, per knob wrapper.
        form.querySelectorAll("[data-policy-key]").forEach(function (wrapper) {
            var key = wrapper.getAttribute("data-policy-key");
            applyKnob(wrapper, knobs[key]);
        });

        // 2) Feature gating (lottery).
        applyFeatures(policy, baseName);

        // 3) Collapse sections/cards that ended up empty.
        collapseEmptySections();

        // 4) Unsafe badges + reward-split hint.
        form.querySelectorAll("[data-policy-key]").forEach(refreshUnsafe);
        refreshRewardSplit();

        // Let submit-pricing recompute against the freshly gated state.
        form.dispatchEvent(new CustomEvent("policy:changed"));
    }

    // Re-run on base change (after the existing _CoinType handler has updated the select) and on
    // any input/change so unsafe badges + the reward-split hint stay live.
    baseSel.addEventListener("change", gate);
    form.addEventListener("input", function (e) {
        if (e.target && e.target.hasAttribute && e.target.hasAttribute("data-policy-input")) {
            form.querySelectorAll("[data-policy-key]").forEach(refreshUnsafe);
            refreshRewardSplit();
            form.dispatchEvent(new CustomEvent("policy:changed"));
        }
    });
    // The family change rebuilds the base <select> in _CoinType's handler; re-gate after it.
    var familySel = document.getElementById("coinType-family");
    if (familySel) { familySel.addEventListener("change", function () { setTimeout(gate, 0); }); }

    gate();
})();
