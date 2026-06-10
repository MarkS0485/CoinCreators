# CoinGen theme — porting conventions

This site is themed with the **CoinGenTheme `pos-system`** demo family (a Tailwind-style
utility template with `dark:` variants). This document tells follow-on agents how to port
the remaining pages consistently **without re-deriving** the theme.

The foundation (assets, `_Layout`, Home, and themed Identity Login/Register) is already in
place. Build new pages against the conventions below.

---

## 1. wwwroot assets — what's there and how to reference it

The theme's assets were copied into `wwwroot/` **preserving the theme's relative folder
names** so the `url(...)` references inside `assets/main.css` (fonts + images) still resolve:

```
wwwroot/
  assets/main.css        ← the one big utility stylesheet (Tailwind-style, with dark: variants)
  assets/main.js         ← theme behaviours: menus, dropdowns, theme toggle, animations
  assets/vendor/images/  ← a few vendor images referenced by the theme
  vendor/*.min.js        ← swiper, leaflet, gsap, scroll-trigger, lenis, split-text,
                           motionpathplugin, springer, number-counter, stack-card,
                           draw-svg, vanilla-infinite-marquee
  fonts/next-sass8d53.*  ← the local icon/custom font (referenced by main.css as ../fonts/…)
  images/                ← all theme images (referenced by main.css as ../images/…)
  favicon.ico / favicon.svg / favicon-96x96.png / apple-touch-icon.png / site.webmanifest
```

Reference them from Razor with **root-absolute (`~/`) paths**, e.g.:

```html
<link rel="stylesheet" href="~/assets/main.css" />
<script src="~/vendor/gsap.min.js"></script>
<img src="~/images/ns-img-26.jpg" alt="…" />
```

`main.css` + all vendor scripts + `main.js` are already loaded by `_Layout`. **Do not
re-link them in a content view.** The primary font is Google **Inter Tight** (loaded in
the layout `<head>`).

> Note: the theme's image filenames are generic (`ns-img-NNN.png`). If you need a specific
> theme image for a section, copy the corresponding `<img src="images/…">` from the matching
> `pos-system-*.html` source page (see the mapping in §5) and prefix it with `~/`.

---

## 2. How a content view must be structured

The shared layout is `Views/Shared/_Layout.cshtml`. It owns `<html>/<head>/<body>`, the
header/nav, the footer, the floating dark/light toggle, and all scripts. A content view is
**just the page content** — no doctype, head, body, header, footer, or script tags.

A typical view:

```cshtml
@{
    ViewData["Title"] = "Pricing";   // drives <title> and is required
}

<section class="lg:py-[100px] py-[50px]">
    <div class="main-container">
        ...your sections here...
    </div>
</section>
```

### Render sections the layout exposes

- `@RenderSection("Styles", required: false)` — extra `<link>`/`<style>` in `<head>`.
- `@RenderSection("Scripts", required: false)` — extra page scripts (e.g. the validation
  partial on form pages). Example:

```cshtml
@section Scripts {
    <partial name="_ValidationScriptsPartial" />
}
```

### MVC views vs Identity Razor Pages

- **MVC views** (`Views/**`) pick up the layout via `Views/_ViewStart.cshtml`
  (`Layout = "_Layout"`). Set only `ViewData["Title"]`.
- **Identity pages** (`Areas/Identity/Pages/Account/**`) pick up the same layout via
  `Areas/Identity/Pages/_ViewStart.cshtml`. Themed `Login` and `Register` already exist as
  full page+model overrides (the `.cshtml.cs` mirrors the default Identity UI logic so the
  post target/validation/flow are unchanged — **only the markup is themed**). To theme more
  Identity pages, copy that pattern: add a `*.cshtml` (+ `*.cshtml.cs` if overriding logic)
  under `Areas/Identity/Pages/Account/`.

---

## 3. Common component class patterns (observed in the theme)

| Concern            | Classes / pattern |
|--------------------|-------------------|
| Page section       | `<section class="lg:py-[100px] py-[50px]">` (alt bg: add `bg-background-3 dark:bg-background-7`) |
| Container          | `<div class="main-container">` (centred, max-width, responsive padding) |
| Grid               | `grid grid-cols-12 gap-6` with children `col-span-12 md:col-span-4` etc. |
| Heading            | `<h1>`/`<h2>`/`<h3>` are pre-styled; tint with `text-secondary dark:text-accent` |
| Body text          | `text-secondary dark:text-accent` (muted: `text-secondary/60 dark:text-accent/60`) |
| Primary button     | `btn btn-primary hover:btn-secondary dark:hover:btn-accent btn-md` (sizes: `btn-sm/md/lg/xl`) |
| Secondary button   | `btn btn-secondary dark:btn-accent btn-md` (also `btn-white`) |
| Card / surface     | `bg-background-1 dark:bg-background-6 rounded-[20px] p-8` |
| Badge              | `badge badge-green` (also `badge-gray/primary/secondary/yellow/cyan/ivory/white/blur/ns`) |
| Form field (auth)  | `class="auth-form-input"` on the `<input>` (full-width, rounded, dark-aware) |
| Inline input (CTA) | `bg-background-1 dark:bg-background-6 shadow-1 px-5 py-3 rounded-full h-12 border border-stroke-3 dark:border-stroke-7 …` |
| Dividers/borders   | `border-stroke-1 dark:border-stroke-8` |

### `dark:` convention

The theme is light/dark via a class on `<html>` (`dark` or `light`), toggled by the
floating `#theme-toggle` button (wired in `main.js`, persisted to `localStorage` key
`color-theme`). Always pair light/dark utilities: `bg-background-4 dark:bg-background-9`,
`text-secondary dark:text-accent`, etc. The `<body>` is `bg-background-4 dark:bg-background-9`.

### Copy-paste snippets

**Section wrapper**
```html
<section class="lg:py-[100px] py-[50px]">
  <div class="main-container"> … </div>
</section>
```

**Primary button (MVC route)**
```cshtml
<a asp-controller="Coins" asp-action="Submit"
   class="btn btn-primary hover:btn-secondary dark:hover:btn-accent btn-md"><span>Build a coin</span></a>
```

**Card**
```html
<div class="bg-background-1 dark:bg-background-6 rounded-[20px] p-8 space-y-3">
  <h3 class="text-secondary dark:text-accent">Title</h3>
  <p class="text-secondary/70 dark:text-accent/70">Body copy.</p>
</div>
```

**Styled form field (keeps Identity/MVC binding + validation)**
```cshtml
<fieldset class="space-y-2 mb-4">
  <label asp-for="Input.Email" class="block text-tagline-2 font-medium text-secondary dark:text-accent"></label>
  <input asp-for="Input.Email" class="auth-form-input" placeholder="name@example.com" />
  <span asp-validation-for="Input.Email" class="text-red-500 text-tagline-3"></span>
</fieldset>
```

---

## 4. Animations & interactive hooks (gotchas)

- **Scroll/entrance animations:** the theme animates elements that carry `data-ns-animate`
  (often with `data-delay="0.3"`, `data-direction`, `data-offset`). Add these to elements
  you want animated; they're optional — plain elements render fine without them.
- **Dark/light toggle:** driven by `#theme-toggle` (with child `#dark-theme-icon` /
  `#light-theme-icon`). Already in `_Layout`; don't duplicate it.
- **Mobile menu:** the hamburger uses class `.nav-hamburger` (open) / `.nav-hamburger-close`
  (close) and the panel uses `.mobile-menu`. Already wired in `_Layout`.
- **Script order matters.** `_Layout` loads the vendor scripts then `main.js` in the theme's
  original order. Put any page-specific JS in `@section Scripts { … }` so it runs after.
- **`main-container` needs top padding under the fixed header.** The header is
  `position: fixed`. Hero sections in the theme already use large top padding
  (`pt-[120px]`/`pt-[150px]`); keep that on the first section of a page or content slides
  under the header. (The layout's TempData alerts use `pt-28` for this reason.)
- Counters animate via `[data-counter]`; marquees, swipers, leaflet maps, stack-cards etc.
  each have their own theme markup — copy from the matching source page if a section needs them.

---

## 5. Page mapping — theme source → site page

Only **Home + auth** were ported in the foundation pass. The rest are for follow-on agents.
Port each from the listed `pos-system-*.html` source (extract surgically — those files are
150–300 KB; grab only the `<main>` content, never the head/header/footer/scripts).

| Theme source HTML                     | Site target                                  | Status |
|---------------------------------------|----------------------------------------------|--------|
| `pos-system.html`                     | `Home/Index`                                 | DONE   |
| `pos-system-login.html`               | Identity `Account/Login`                     | DONE   |
| `pos-system-signup.html`              | Identity `Account/Register`                  | DONE   |
| `pos-system-features.html`            | `Home/Features`                              | TODO   |
| `pos-system-pricing.html`             | `Home/Pricing` (new action+view)             | TODO   |
| `pos-system-about.html`               | `Home/About` (new action+view)               | TODO   |
| `pos-system-contact.html`             | `Home/Contact` (new action+view)             | TODO   |
| `pos-system-privacy-policy.html`      | `Home/Privacy`                               | TODO   |
| `pos-system-terms-conditions.html`    | `Home/Terms`                                 | TODO   |
| `pos-system-download.html`            | `Coins/Index` (My Coins) — list styling      | TODO   |
| `pos-system-faq.html`                 | optional FAQ page                             | TODO   |
| `404.html`                            | `Views/Shared/Error.cshtml`                  | TODO   |
| (themed form components)              | `Coins/Submit`, `Coins/Confirm`, `Coins/Pay` | TODO   |

> The header/footer in `_Layout` already link to `Home/Pricing`, `Home/About`,
> `Home/Contact`. Those actions/views don't exist yet — adding them (per the mapping) is
> part of the follow-on work; until then those links 404. The `HomeController` currently has
> `Index`, `Features`, `Privacy`, `Terms`, `Error`.

---

## 6. What stayed functional (do not break)

- All existing routes, controllers, forms, and validation are intact — this was a
  visual/structural port only.
- Identity Login/Register post targets, antiforgery, and field bindings
  (`Input.Email`/`Input.Password`/`Input.RememberMe`/`Input.ConfirmPassword`) are unchanged.
- `_Layout` still renders `TempData["Message"]` / `TempData["Error"]` flash alerts
  (restyled to theme surfaces).
- The old Bootstrap assets under `wwwroot/lib`, `wwwroot/css/site.css`, `wwwroot/js/site.js`
  are still present but no longer referenced by the main layout. The jQuery validation libs
  under `wwwroot/lib` are still used by `_ValidationScriptsPartial` on form pages — leave them.
