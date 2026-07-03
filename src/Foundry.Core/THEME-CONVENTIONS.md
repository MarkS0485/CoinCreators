# CoinGen theme  -  porting conventions

This site is themed with the **CoinGenTheme `pos-system`** demo family (a Tailwind-style
utility template with `dark:` variants). This document tells follow-on agents how to port
the remaining pages consistently **without re-deriving** the theme.

The foundation (assets, `_Layout`, Home, and themed Identity Login/Register) is already in
place. Build new pages against the conventions below.

---

## 1. wwwroot assets  -  what's there and how to reference it

The theme's assets were copied into `wwwroot/` **preserving the theme's relative folder
names** so the `url(...)` references inside `assets/main.css` (fonts + images) still resolve:

```
wwwroot/
  assets/main.css        <- the one big utility stylesheet (Tailwind-style, with dark: variants)
  assets/main.js         <- theme behaviours: menus, dropdowns, theme toggle, animations
  assets/vendor/images/  <- a few vendor images referenced by the theme
  vendor/*.min.js        <- swiper, leaflet, gsap, scroll-trigger, lenis, split-text,
                           motionpathplugin, springer, number-counter, stack-card,
                           draw-svg, vanilla-infinite-marquee
  fonts/next-sass8d53.*  <- the local icon/custom font (referenced by main.css as ../fonts/...)
  images/                <- all theme images (referenced by main.css as ../images/...)
  favicon.ico / favicon.svg / favicon-96x96.png / apple-touch-icon.png / site.webmanifest
```

Reference them from Razor with **root-absolute (`~/`) paths**, e.g.:

```html
<link rel="stylesheet" href="~/assets/main.css" />
<script src="~/vendor/gsap.min.js"></script>
<img src="~/images/ns-img-26.jpg" alt="..." />
```

`main.css` + all vendor scripts + `main.js` are already loaded by `_Layout`. **Do not
re-link them in a content view.** The primary font is Google **Inter Tight** (loaded in
the layout `<head>`).

> Note: the theme's image filenames are generic (`ns-img-NNN.png`). If you need a specific
> theme image for a section, copy the corresponding `<img src="images/...">` from the matching
> `pos-system-*.html` source page (see the mapping in s.5) and prefix it with `~/`.

---

## 2. How a content view must be structured

The shared layout is `Views/Shared/_Layout.cshtml`. It owns `<html>/<head>/<body>`, the
header/nav, the footer, the floating dark/light toggle, and all scripts. A content view is
**just the page content**  -  no doctype, head, body, header, footer, or script tags.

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

- `@RenderSection("Styles", required: false)`  -  extra `<link>`/`<style>` in `<head>`.
- `@RenderSection("Scripts", required: false)`  -  extra page scripts (e.g. the validation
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
  post target/validation/flow are unchanged  -  **only the markup is themed**). To theme more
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
| Inline input (CTA) | `bg-background-1 dark:bg-background-6 shadow-1 px-5 py-3 rounded-full h-12 border border-stroke-3 dark:border-stroke-7 ...` |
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
  <div class="main-container"> ... </div>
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

## 3b. Design scales  -  pick from these, don't invent values

The theme tokens give a scale for everything; the drift problem was views reaching for one-off
arbitrary values (`pt-28`, `px-[18px]`, `/55`, `text-heading-4` vs `-5` for the same role). Pick
from the scales below so the same role always looks the same.

### Spacing

| Role | Use | Don't |
|------|-----|-------|
| Page section padding | `<section class="lg:py-[100px] py-[50px]">` | one-off `py-[80px]` etc. |
| Card padding (public) | `p-8` (large hero cards: `p-8 lg:p-10`) | `p-6`, `p-7`, `px-[18px]` |
| Card padding (admin)  | `p-6` | `p-5`, `p-4` |
| Grid / flex gaps | `gap-2` tight . `gap-4` default . `gap-6` between sections . `gap-8` major | `gap-3`, `gap-5` |
| Stack rhythm inside a card | `space-y-3` (or `space-y-4` for prose-heavy cards) | mixed per card |

Prefer the **`<ui-card>` / `<admin-card>`** components (see s.3c) so padding/radius come from one place.

### Emphasis (text opacity)  -  one value per role

| Role | Use |
|------|-----|
| Primary text / headings | `text-secondary dark:text-accent` (full) |
| Body copy | `text-secondary/80 dark:text-accent/80` |
| Muted / meta / captions | `text-secondary/60 dark:text-accent/60` |
| Faint hint / footnote | `text-secondary/50 dark:text-accent/50` |

Use **only** `/80`, `/60`, `/50` for de-emphasis  -  not `/55`, `/70`-on-some-pages, `/40`-elsewhere.
(`/40` is reserved for the admin sidebar group labels.)

### Heading hierarchy  -  one `<h1>` per page, then descend

| Level | Role | Class |
|-------|------|-------|
| `h1` | Page title  -  exactly once per page | hero via `_PageHero`; admin via `_AdminPageHeader` (`text-heading-4`) |
| `h2` | Section heading | `_SectionHeader` (or a plain `<h2>`) |
| `h3` | Card / sub-section title | `text-heading-5` |
| `h4` | Detail within a card | `text-heading-6` |

Admin page titles are **always `text-heading-4`** (use `_AdminPageHeader`), never `-5`.

---

## 3c. Shared components  -  reuse these instead of re-deriving

The whole point of this doc (s.intro) is to port pages **without re-deriving** the theme. These
shared pieces exist so common shapes are written once. Reach for them before hand-rolling markup.

| Component | What it is | Where |
|-----------|------------|-------|
| `_PageHero` (partial) | Once-per-page `h1` hero: badge + title + lead | `Views/Shared`, model `ViewModels.PageHero` |
| `_SectionHeader` (partial) | Repeatable in-page `h2` section intro: badge + title + lead | `Views/Shared`, model `ViewModels.SectionHeader` |
| `<ui-card>` (tag helper) | The public card surface (`bg-background-1 dark:bg-background-6 rounded-[20px] p-8`); `alt` = muted surface, `pad="..."` to override, extra classes (col-span/spacing) pass through | `TagHelpers/UiCardTagHelper` |
| `_EmptyState` (partial) | "You have no X yet -> do Y" card | `Views/Shared`, model `ViewModels.EmptyState` |
| `_FieldTip` (partial) | Inline  help bubble next to a form label | `Views/Coins/Sections/_FieldTip` |
| `_AdminPageHeader` (partial) | Admin page title (+ optional back link) at one fixed size | `Areas/Admin/Views/Shared`, model `Admin.Models.AdminPageHeader` |
| `<admin-card>` (tag helper) | The admin card surface; `title="..."` adds the standard header bar, else padded surface | `TagHelpers/AdminCardTagHelper` |
| `AdminUi` (static) | Single source of truth for status -> badge/button colour, `HealthDot`, and `Humanize` | `Areas/Admin/Models/AdminUi` |

Tag helpers are registered globally via `@addTagHelper *, Foundry.Core` in both
`Views/_ViewImports.cshtml` and `Areas/Admin/Views/_ViewImports.cshtml`.

> **Next consolidation (not done yet):** a shared form-field (label + `_FieldTip` + input +
> validation) for the `Coins/Submit` sections and the admin Setup/Settings forms, which still
> hand-build fieldsets and repeat inline `input`/`label`/`area` class strings at inconsistent
> heights. Deferred from the first cleanup pass because it touches form binding/validation; do it as
> a `ModelExpression`-based tag helper so `asp-for`/`asp-validation-for` stay intact.

---

## 4. Animations & interactive hooks (gotchas)

- **Scroll/entrance animations:** the theme animates elements that carry `data-ns-animate`
  (often with `data-delay="0.3"`, `data-direction`, `data-offset`). Add these to elements
  you want animated; they're optional  -  plain elements render fine without them.
- **Dark/light toggle:** driven by `#theme-toggle` (with child `#dark-theme-icon` /
  `#light-theme-icon`). Already in `_Layout`; don't duplicate it.
- **Mobile menu:** the hamburger uses class `.nav-hamburger` (open) / `.nav-hamburger-close`
  (close) and the panel uses `.mobile-menu`. Already wired in `_Layout`.
- **Script order matters.** `_Layout` loads the vendor scripts then `main.js` in the theme's
  original order. Put any page-specific JS in `@section Scripts { ... }` so it runs after.
- **`main-container` needs top padding under the fixed header.** The header is
  `position: fixed`. Hero sections in the theme already use large top padding
  (`pt-[120px]`/`pt-[150px]`); keep that on the first section of a page or content slides
  under the header. (The layout's TempData alerts use `pt-28` for this reason.)
- Counters animate via `[data-counter]`; marquees, swipers, leaflet maps, stack-cards etc.
  each have their own theme markup  -  copy from the matching source page if a section needs them.
- **Cross-area links in `_Layout` must be area-qualified.** `_Layout` is *also* the layout for the
  Identity Razor Pages (`Areas/Identity/Pages/_ViewStart.cshtml`). A link that omits `asp-area`
  inherits the *ambient* area, so on an Identity page a bare `<a asp-controller="Home" ...>` resolves
  to `/Identity/Home/Index` and traps the user inside `/Identity`. Every public (default-area) link
  in the header/footer therefore carries **`asp-area=""`**; Identity links use `asp-area="Identity"`
  and admin links `asp-area="Admin"`. When you add a nav/footer link, set `asp-area` explicitly.

---

## 5. Page mapping  -  theme source -> site page

Only **Home + auth** were ported in the foundation pass. The rest are for follow-on agents.
Port each from the listed `pos-system-*.html` source (extract surgically  -  those files are
150-300 KB; grab only the `<main>` content, never the head/header/footer/scripts).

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
| `pos-system-download.html`            | `Coins/Index` (My Coins)  -  list styling      | TODO   |
| `pos-system-faq.html`                 | optional FAQ page                             | TODO   |
| `404.html`                            | `Views/Shared/Error.cshtml`                  | TODO   |
| (themed form components)              | `Coins/Submit`, `Coins/Confirm`, `Coins/Pay` | TODO   |

> The header/footer in `_Layout` already link to `Home/Pricing`, `Home/About`,
> `Home/Contact`. Those actions/views don't exist yet  -  adding them (per the mapping) is
> part of the follow-on work; until then those links 404. The `HomeController` currently has
> `Index`, `Features`, `Privacy`, `Terms`, `Error`.

---

## 6. What stayed functional (do not break)

- All existing routes, controllers, forms, and validation are intact  -  this was a
  visual/structural port only.
- Identity Login/Register post targets, antiforgery, and field bindings
  (`Input.Email`/`Input.Password`/`Input.RememberMe`/`Input.ConfirmPassword`) are unchanged.
- `_Layout` still renders `TempData["Message"]` / `TempData["Error"]` flash alerts
  (restyled to theme surfaces).
- The old Bootstrap assets under `wwwroot/lib`, `wwwroot/css/site.css`, `wwwroot/js/site.js`
  are still present but no longer referenced by the main layout. The jQuery validation libs
  under `wwwroot/lib` are still used by `_ValidationScriptsPartial` on form pages  -  leave them.
