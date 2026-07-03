// submit-wizard.js  -  the 7-step "Create a coin" wizard shell.
//
// Progressive enhancement: this script turns ONE long form (#submit-form) into a gated, stepped
// wizard. With JS disabled the page is plain CSS (the `.wizard-nojs` rules in Submit.cshtml show
// every step and the Submit button), so the form is always submittable. Everything here is UI  -  no
// field names/ids change, so policy-gating.js and submit-pricing.js keep working unchanged, and the
// POST still binds the whole CoinRecipeForm.
//
// Responsibilities:
//   * Step navigation (Back / Next / progress-rail jumps), showing one step at a time.
//   * GATING: Next is blocked until the current step's required inputs are valid (uses the browser's
//     constraint validation + a couple of bespoke checks, e.g. the genesis pubkey format).
//   * Live BASE PANEL on step 1, driven by #base-meta + the base <select>.
//   * BRANDING pre-fill on step 2: derive binary/brand/conf/dir names from the coin name/ticker
//     until the user edits a field (then leave that field alone).
//   * Client-side KEYPAIR generation in step 3 via bitcore-lib (private key never posts).
//   * Auto-anchor toggle reveal in step 6.
//   * REVIEW summary on step 7.
//   * On a failed server POST (re-rendered with validation errors) jump to the first step that
//     contains an error so the user sees it.
(function () {
    "use strict";

    var form = document.getElementById("submit-form");
    if (!form) { return; }

    // Mark JS as on so the wizard-nojs fallback CSS no longer applies (reveals the stepped UI).
    form.classList.remove("wizard-nojs");

    var steps = Array.prototype.slice.call(form.querySelectorAll(".wizard-step"));
    var pills = Array.prototype.slice.call(document.querySelectorAll("[data-step-pill]"));
    var btnBack = document.getElementById("wizard-back");
    var btnNext = document.getElementById("wizard-next");
    var btnSubmit = document.getElementById("wizard-submit");
    var gateNote = document.getElementById("wizard-gate-note");
    if (steps.length === 0) { return; }

    var TOTAL = steps.length;
    var current = 1;

    function stepEl(n) {
        for (var i = 0; i < steps.length; i++) {
            if (Number(steps[i].getAttribute("data-step")) === n) { return steps[i]; }
        }
        return null;
    }

    // ---- Validation: is every required control in a given step currently valid? --------------
    // Uses native constraint validation (asp-for emits required/maxlength/etc. via unobtrusive
    // validation attributes the browser also honours) plus our explicit data-step-required markers
    // and the genesis-pubkey format check. Disabled/hidden controls are skipped.
    // A control is "active" (must validate) unless it is disabled or sits inside a policy-gated
    // wrapper that has been hidden (.hidden) by policy-gating.js. We deliberately do NOT use
    // offset/visibility here, because the STEP itself may be display:none when we validate it (e.g.
    // a forward rail-jump validates intervening hidden steps)  -  and we still want those checked.
    function isFieldActive(el) {
        if (el.disabled || el.type === "hidden") { return false; }
        var node = el;
        while (node && node !== form) {
            if (node.classList && node.classList.contains("hidden") &&
                !(node.classList.contains("wizard-step"))) {
                return false; // inside a gated-out card/section/feature wrapper
            }
            node = node.parentElement;
        }
        return true;
    }

    function genesisPubkeyValid() {
        var el = form.querySelector("[data-genesis-pubkey]");
        if (!el) { return true; }
        var v = (el.value || "").trim();
        return /^04[0-9a-fA-F]{128}$/.test(v);
    }

    function stepValid(n) {
        var el = stepEl(n);
        if (!el) { return true; }

        // Native required/constraint checks on every active control in the step.
        var controls = el.querySelectorAll("input, select, textarea");
        for (var i = 0; i < controls.length; i++) {
            var c = controls[i];
            if (!isFieldActive(c)) { continue; }
            if (typeof c.checkValidity === "function" && !c.checkValidity()) {
                return false;
            }
        }

        // Step 3: the genesis pubkey must be a well-formed uncompressed key.
        if (n === 3 && !genesisPubkeyValid()) { return false; }

        return true;
    }

    // Surface native validation messages on the offending controls in a step.
    function reportStep(n) {
        var el = stepEl(n);
        if (!el) { return; }
        var controls = el.querySelectorAll("input, select, textarea");
        for (var i = 0; i < controls.length; i++) {
            var c = controls[i];
            if (!isFieldActive(c)) { continue; }
            if (typeof c.reportValidity === "function" && !c.checkValidity()) {
                c.reportValidity();
                return;
            }
        }
        if (n === 3 && !genesisPubkeyValid()) {
            var pk = form.querySelector("[data-genesis-pubkey]");
            var err = document.getElementById("genesis-pubkey-error");
            if (err) { err.classList.remove("hidden"); }
            if (pk && typeof pk.focus === "function") { pk.focus(); }
        }
    }

    // ---- Show a given step + sync the rail / buttons -----------------------------------------
    function show(n) {
        n = Math.max(1, Math.min(TOTAL, n));
        current = n;
        for (var i = 0; i < steps.length; i++) {
            var sn = Number(steps[i].getAttribute("data-step"));
            steps[i].classList.toggle("hidden", sn !== n);
        }
        pills.forEach(function (p) {
            var pn = Number(p.getAttribute("data-step-pill"));
            p.setAttribute("data-state", pn === n ? "active" : (pn < n ? "done" : ""));
        });

        if (btnBack) { btnBack.disabled = (n === 1); }
        var last = (n === TOTAL);
        if (btnNext) { btnNext.classList.toggle("hidden", last); }
        if (btnSubmit) { btnSubmit.classList.toggle("hidden", !last); }
        if (gateNote) { gateNote.classList.add("hidden"); }

        if (last) { buildReview(); }

        // Re-gating depends on the base/family controls existing; fire a pass so panels/pricing
        // reflect the freshly shown step. (policy-gating listens for input/change too.)
        try { form.dispatchEvent(new CustomEvent("policy:changed")); } catch (e) { /* older browsers */ }

        // Keep the active rail pill in view on small screens.
        var pill = document.querySelector('[data-step-pill="' + n + '"]');
        if (pill && pill.scrollIntoView) { pill.scrollIntoView({ block: "nearest", inline: "center" }); }
        window.scrollTo({ top: 0, behavior: "smooth" });
    }

    function goNext() {
        if (!stepValid(current)) {
            if (gateNote) {
                gateNote.textContent = "Please complete the highlighted fields on this step before continuing.";
                gateNote.classList.remove("hidden");
            }
            reportStep(current);
            return;
        }
        show(current + 1);
    }

    function goBack() { show(current - 1); }

    // Rail jumps: only allow jumping BACK freely; jumping forward requires the in-between steps to
    // be valid (so you can't skip a required step). Jumping to the current/earlier step is always OK.
    function gotoStep(target) {
        if (target <= current) { show(target); return; }
        for (var n = current; n < target; n++) {
            if (!stepValid(n)) { show(n); reportStep(n); return; }
        }
        show(target);
    }

    if (btnNext) { btnNext.addEventListener("click", goNext); }
    if (btnBack) { btnBack.addEventListener("click", goBack); }
    pills.forEach(function (p) {
        var btn = p.querySelector("[data-step-goto]");
        if (btn) {
            btn.addEventListener("click", function () {
                gotoStep(Number(btn.getAttribute("data-step-goto")));
            });
        }
    });

    // ---- Live re-evaluate the gate note as the user edits the current step -------------------
    form.addEventListener("input", function () {
        if (gateNote && !gateNote.classList.contains("hidden") && stepValid(current)) {
            gateNote.classList.add("hidden");
        }
    });

    // ==========================================================================================
    // STEP 1  -  live base panel
    // ==========================================================================================
    (function basePanel() {
        var metaEl = document.getElementById("base-meta");
        var baseSel = document.getElementById("coinType-base");
        if (!metaEl || !baseSel) { return; }

        var meta;
        try { meta = JSON.parse(metaEl.textContent || "[]"); } catch (e) { return; }
        if (!Array.isArray(meta)) { return; }

        var byName = {};
        meta.forEach(function (m) { if (m && m.name) { byName[m.name.toLowerCase()] = m; } });

        var elName = document.getElementById("base-panel-name");
        var elHook = document.getElementById("base-panel-hook");
        var elFamily = document.getElementById("base-panel-family");
        var elVersion = document.getElementById("base-panel-version");
        var elAlgo = document.getElementById("base-panel-algo");
        var elStatus = document.getElementById("base-panel-status");

        var familyLabels = {
            Pow: "Proof-of-Work", Masternode: "Masternode", Pos: "Proof-of-Stake", Token: "Token / asset"
        };

        function update() {
            var info = byName[(baseSel.value || "").toLowerCase()];
            if (!info) {
                if (elName) { elName.textContent = baseSel.value || " - "; }
                return;
            }
            if (elName) { elName.textContent = info.name; }
            if (elHook) { elHook.textContent = info.hook || ""; }
            if (elFamily) { elFamily.textContent = familyLabels[info.family] || info.family || " - "; }
            if (elVersion) { elVersion.textContent = info.baseVersion || " - "; }
            if (elAlgo) { elAlgo.textContent = info.algorithm || " - "; }
            if (elStatus) { elStatus.textContent = info.status === "Available" ? "Available" : (info.status || ""); }
        }

        baseSel.addEventListener("change", update);
        // The family change rebuilds the base <select> in _CoinType's own handler; re-read after it.
        var familySel = document.getElementById("coinType-family");
        if (familySel) { familySel.addEventListener("change", function () { setTimeout(update, 0); }); }
        update();
    })();

    // ==========================================================================================
    // STEP 2  -  branding pre-fill from the coin name / ticker
    // ==========================================================================================
    (function brandingPrefill() {
        var nameEl = form.querySelector("[name='Identity.Name']");
        var tickerEl = form.querySelector("[name='Identity.Ticker']");
        if (!nameEl) { return; }

        var targets = {};
        form.querySelectorAll("[data-brand-from]").forEach(function (el) {
            targets[el.getAttribute("data-brand-from")] = el;
        });

        // Track which derived fields the user has hand-edited; once edited we stop auto-filling them.
        var touched = {};
        Object.keys(targets).forEach(function (key) {
            var el = targets[key];
            // A non-empty server-rendered value counts as user-owned (e.g. a re-rendered failed post).
            if (el.value && el.value.trim() !== "") { touched[key] = true; }
            el.addEventListener("input", function () { touched[key] = true; });
        });

        function slug(s) { return (s || "").toLowerCase().replace(/[^a-z0-9]+/g, ""); }
        function titleish(s) {
            // "my coin" -> "MyCoin"; keep existing capitalisation tokens reasonably.
            return (s || "").trim().replace(/[^a-zA-Z0-9 ]+/g, "").split(/\s+/)
                .filter(Boolean).map(function (w) { return w.charAt(0).toUpperCase() + w.slice(1); }).join("");
        }

        function derive() {
            var name = nameEl.value || "";
            var slugged = slug(name);
            var camel = titleish(name);
            if (!slugged && !camel) { return; }

            var values = {
                binary: slugged ? slugged + "d" : "",
                brand: name.trim(),
                conf: slugged ? slugged + ".conf" : "",
                dirUnix: camel,
                dirOther: camel
            };
            Object.keys(values).forEach(function (key) {
                var el = targets[key];
                if (el && !touched[key] && values[key]) { el.value = values[key]; }
            });
            // Pricing watches these; a programmatic change needs an event to be noticed.
            try { form.dispatchEvent(new Event("input", { bubbles: true })); } catch (e) { /* noop */ }
        }

        nameEl.addEventListener("input", derive);
        if (tickerEl) { tickerEl.addEventListener("input", derive); }
    })();

    // ==========================================================================================
    // STEP 3  -  client-side keypair generation + pubkey validation
    // ==========================================================================================
    (function genesisKey() {
        var genBtn = document.getElementById("gen-keypair");
        var pubkeyEl = form.querySelector("[data-genesis-pubkey]");
        var resultBox = document.getElementById("gen-keypair-result");
        var wifEl = document.getElementById("gen-wif");
        var errEl = document.getElementById("gen-keypair-error");
        var pkErr = document.getElementById("genesis-pubkey-error");

        // Live pubkey format feedback.
        if (pubkeyEl && pkErr) {
            pubkeyEl.addEventListener("input", function () {
                var v = (pubkeyEl.value || "").trim();
                pkErr.classList.toggle("hidden", v === "" || /^04[0-9a-fA-F]{128}$/.test(v));
            });
        }

        if (genBtn && pubkeyEl) {
            genBtn.addEventListener("click", function () {
                if (errEl) { errEl.classList.add("hidden"); }
                var bitcore;
                try { bitcore = require("bitcore-lib"); } catch (e) { bitcore = window.bitcore; }
                if (!bitcore || !bitcore.PrivateKey) {
                    if (errEl) { errEl.textContent = "Key generator failed to load. Please paste a public key instead."; errEl.classList.remove("hidden"); }
                    return;
                }
                try {
                    var priv = new bitcore.PrivateKey();
                    // Genesis coinbase keys are conventionally UNCOMPRESSED (130 hex, 04-prefixed).
                    var pub = priv.toPublicKey();
                    var uncompressedHex;
                    try {
                        uncompressedHex = bitcore.PublicKey.fromPoint(pub.point, false).toString();
                    } catch (e2) {
                        uncompressedHex = pub.toString(); // fallback (compressed)  -  still posts/validates server-side
                    }
                    pubkeyEl.value = uncompressedHex;
                    if (wifEl) { wifEl.value = priv.toWIF(); }
                    if (resultBox) { resultBox.classList.remove("hidden"); }
                    if (pkErr) { pkErr.classList.add("hidden"); }
                    // Let pricing/gating notice the changed pubkey.
                    try { form.dispatchEvent(new Event("input", { bubbles: true })); } catch (e3) { /* noop */ }
                } catch (err) {
                    if (errEl) { errEl.textContent = "Could not generate a keypair in this browser. Please paste a public key instead."; errEl.classList.remove("hidden"); }
                }
            });
        }
    })();

    // ---- Copy-to-clipboard buttons (WIF etc.) ------------------------------------------------
    document.querySelectorAll("[data-copy-target]").forEach(function (btn) {
        btn.addEventListener("click", function () {
            var target = document.getElementById(btn.getAttribute("data-copy-target"));
            if (!target) { return; }
            var done = function () {
                var span = btn.querySelector("span") || btn;
                var old = span.textContent;
                span.textContent = "Copied";
                setTimeout(function () { span.textContent = old; }, 1400);
            };
            if (navigator.clipboard && navigator.clipboard.writeText) {
                navigator.clipboard.writeText(target.value).then(done, function () { target.select(); });
            } else {
                target.select();
                try { document.execCommand("copy"); done(); } catch (e) { /* noop */ }
            }
        });
    });

    // ==========================================================================================
    // STEP 6  -  reveal the auto-anchor count when enabled
    // ==========================================================================================
    (function autoAnchor() {
        var toggle = document.getElementById("auto-anchor-toggle");
        var wrap = document.getElementById("auto-anchor-count-wrap");
        if (!toggle || !wrap) { return; }
        function sync() { wrap.classList.toggle("hidden", !toggle.checked); }
        toggle.addEventListener("change", sync);
        sync();
    })();

    // ==========================================================================================
    // STEP 7  -  review summary, built from current form values
    // ==========================================================================================
    function val(name) {
        var el = form.querySelector("[name='" + name + "']");
        if (!el) { return ""; }
        if (el.type === "checkbox") { return el.checked ? "Yes" : "No"; }
        return (el.value || "").trim();
    }

    function buildReview() {
        var dl = document.getElementById("wizard-review");
        if (!dl) { return; }
        var anchor = val("Checkpointing.EnableAutoAnchor") === "Yes";
        var rows = [
            ["Coin family", document.getElementById("coinType-family") ? selText("coinType-family") : ""],
            ["Base chain", val("CoinType.Base")],
            ["Algorithm", val("CoinType.Algorithm")],
            ["Name", val("Identity.Name")],
            ["Ticker", val("Identity.Ticker")],
            ["Binary", val("Branding.BinaryName")],
            ["Config file", val("Branding.ConfFileName")],
            ["Genesis reward (sat)", val("GenesisRewardSatoshis")],
            ["Genesis key", shorten(val("Identity.GenesisPubKeyHex"))],
            ["Auto-anchor", anchor ? (val("Checkpointing.AutoAnchorCount") + " checkpoint(s)") : "Off"]
        ];
        var html = "";
        rows.forEach(function (r) {
            if (!r[1]) { return; }
            html += '<div class="flex items-start justify-between gap-4 border-b border-stroke-1 dark:border-stroke-8 pb-2">' +
                '<dt class="text-secondary/65 dark:text-accent/65">' + esc(r[0]) + '</dt>' +
                '<dd class="text-secondary dark:text-accent font-medium text-right break-all">' + esc(r[1]) + '</dd></div>';
        });
        dl.innerHTML = html;
    }

    function selText(id) {
        var sel = document.getElementById(id);
        if (!sel || sel.selectedIndex < 0) { return ""; }
        return sel.options[sel.selectedIndex].textContent.trim();
    }
    function shorten(s) { return s && s.length > 22 ? s.slice(0, 10) + "..." + s.slice(-8) : s; }
    function esc(s) {
        return String(s).replace(/[&<>"']/g, function (c) {
            return { "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c];
        });
    }

    // ==========================================================================================
    // Initial step: if the server re-rendered with validation errors, jump to the first step that
    // contains one. Otherwise start at step 1.
    // ==========================================================================================
    function firstErrorStep() {
        // ASP.NET unobtrusive validation marks invalid spans with .field-validation-error and adds
        // text; also catch our model-level summary. Find the earliest step holding an error message.
        for (var i = 0; i < steps.length; i++) {
            var sn = Number(steps[i].getAttribute("data-step"));
            var errs = steps[i].querySelectorAll(".field-validation-error, .input-validation-error");
            for (var j = 0; j < errs.length; j++) {
                var txt = (errs[j].textContent || "").trim();
                if (txt.length > 0 || errs[j].classList.contains("input-validation-error")) { return sn; }
            }
        }
        return 1;
    }

    show(firstErrorStep());
})();
