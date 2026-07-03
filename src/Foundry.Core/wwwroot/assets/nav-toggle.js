/*
 * nav-toggle.js  -  top-level mobile menu open/close wiring.
 *
 * The theme's main.js does NOT wire the hamburger to the mobile menu panel
 * (its sidebarAnimation targets a .sidebar that doesn't exist here, and
 * MobileMenuAccordion only handles the in-menu submenu toggles). This focused,
 * self-contained initializer opens/closes the `.mobile-menu` panel and leaves
 * the existing submenu accordion behaviour untouched.
 *
 * Panel hidden state (from _Layout.cshtml): invisible opacity-0 translate-y-4
 * Panel shown  state:                       visible   opacity-100 translate-y-0
 */
(function () {
  "use strict";

  function init() {
    var menu = document.querySelector(".mobile-menu");
    var hamburger = document.querySelector(".nav-hamburger");
    var closeBtn = document.querySelector(".nav-hamburger-close");

    // Null-safe: if the panel or opener is absent, do nothing.
    if (!menu || !hamburger) return;

    var HIDDEN = ["invisible", "opacity-0", "translate-y-4"];
    var SHOWN = ["visible", "opacity-100", "translate-y-0"];

    function isOpen() {
      return menu.classList.contains("visible");
    }

    function openMenu() {
      HIDDEN.forEach(function (c) { menu.classList.remove(c); });
      SHOWN.forEach(function (c) { menu.classList.add(c); });
      hamburger.setAttribute("aria-expanded", "true");
    }

    function closeMenu() {
      SHOWN.forEach(function (c) { menu.classList.remove(c); });
      HIDDEN.forEach(function (c) { menu.classList.add(c); });
      hamburger.setAttribute("aria-expanded", "false");
    }

    hamburger.setAttribute("aria-expanded", "false");

    hamburger.addEventListener("click", function (e) {
      e.preventDefault();
      e.stopPropagation();
      if (isOpen()) { closeMenu(); } else { openMenu(); }
    });

    if (closeBtn) {
      closeBtn.addEventListener("click", function (e) {
        e.preventDefault();
        e.stopPropagation();
        closeMenu();
      });
    }

    // Clicking a navigation link inside the menu closes it (but not the
    // submenu accordion toggle buttons, which only expand sub-lists).
    menu.addEventListener("click", function (e) {
      var link = e.target && typeof e.target.closest === "function"
        ? e.target.closest("a")
        : null;
      if (link) { closeMenu(); }
    });

    // Escape closes the menu.
    document.addEventListener("keydown", function (e) {
      if ((e.key === "Escape" || e.key === "Esc") && isOpen()) {
        closeMenu();
      }
    });

    // Clicking outside the panel (and not on the hamburger) closes it.
    document.addEventListener("click", function (e) {
      if (!isOpen()) return;
      var t = e.target;
      if (!t || typeof t.closest !== "function") return;
      if (t.closest(".mobile-menu") || t.closest(".nav-hamburger")) return;
      closeMenu();
    });
  }

  if (document.readyState === "loading") {
    document.addEventListener("DOMContentLoaded", init);
  } else {
    init();
  }
})();
