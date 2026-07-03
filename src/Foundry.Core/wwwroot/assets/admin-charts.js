/*
  admin-charts.js  -  shared Highcharts theme + helpers for the admin dashboards.
  Applies a transparent, theme-aware look (text colour follows the page, so it
  works in both light and dark mode) and a palette aligned to the admin colour
  rules (green=good, red=bad, yellow=pending, blue/primary=info).

  Views build charts with the convenience helpers, e.g.:
    AdminCharts.line('chart-revenue', { categories: [...], series: [...] }, { yTitle: 'GBP' });
    AdminCharts.donut('chart-status', [{name:'Paid', y:12, color: AdminCharts.colors.green}, ...]);
    AdminCharts.column('chart-tier', { categories:[...], series:[...] });
  Highcharts core + modules must be loaded before this file.
*/
(function () {
    var win = window;
    if (typeof win.Highcharts === 'undefined') { win.AdminCharts = { unavailable: true }; return; }
    var H = win.Highcharts;

    function cssVar(name, fallback) {
        var v = getComputedStyle(document.documentElement).getPropertyValue(name);
        return (v && v.trim()) || fallback;
    }
    function textColor() {
        // The admin <body> has no explicit `color` set, so getComputedStyle(body).color
        // resolves to the UA default (black)  -  which is invisible on the dark admin theme.
        // Derive the colour from the active theme instead: --color-accent (near-white) in
        // dark mode, --color-secondary (near-black) in light mode. Falls back to a readable
        // light value so chart text is never dark-on-dark.
        var dark = document.documentElement.classList.contains('dark');
        if (dark) {
            return cssVar('--color-accent', '#fcfcfc');
        }
        return cssVar('--color-secondary', '#1a1a1c');
    }

    var colors = {
        primary: cssVar('--color-primary-500', '#6366f1'),
        green: cssVar('--color-ns-green', '#16a34a'),
        red: cssVar('--color-ns-red', '#dc2626'),
        yellow: cssVar('--color-ns-yellow', '#eab308'),
        cyan: cssVar('--color-ns-cyan', '#06b6d4'),
        grid: 'rgba(128,128,128,.18)'
    };
    var palette = [colors.primary, colors.green, colors.yellow, colors.cyan, colors.red, '#a855f7', '#f97316'];

    function applyTheme() {
        var tc = textColor();
        H.setOptions({
            colors: palette,
            chart: { backgroundColor: 'transparent', style: { fontFamily: 'inherit' } },
            title: { style: { color: tc, fontWeight: '600', fontSize: '14px' } },
            subtitle: { style: { color: tc } },
            xAxis: { labels: { style: { color: tc } }, lineColor: colors.grid, tickColor: colors.grid, gridLineColor: colors.grid, title: { style: { color: tc } } },
            yAxis: { labels: { style: { color: tc } }, gridLineColor: colors.grid, title: { style: { color: tc } } },
            legend: { itemStyle: { color: tc }, itemHoverStyle: { color: colors.primary } },
            tooltip: { backgroundColor: 'rgba(20,20,28,.92)', style: { color: '#fff' }, borderWidth: 0 },
            credits: { enabled: false },
            plotOptions: {
                series: { animation: { duration: 400 } },
                pie: { dataLabels: { style: { color: tc, textOutline: 'none' } } }
            },
            accessibility: { enabled: true }
        });
    }
    applyTheme();

    function line(id, data, opts) {
        opts = opts || {};
        if (!document.getElementById(id)) { return null; }
        return H.chart(id, {
            chart: { type: opts.area ? 'area' : 'line', height: opts.height || 260 },
            title: { text: opts.title || null },
            xAxis: { categories: data.categories, crosshair: true },
            yAxis: { title: { text: opts.yTitle || null }, min: 0 },
            legend: { enabled: data.series && data.series.length > 1 },
            plotOptions: { area: { fillOpacity: 0.15, marker: { enabled: false } }, line: { marker: { enabled: false } } },
            series: data.series
        });
    }

    function column(id, data, opts) {
        opts = opts || {};
        if (!document.getElementById(id)) { return null; }
        return H.chart(id, {
            chart: { type: opts.bar ? 'bar' : 'column', height: opts.height || 260 },
            title: { text: opts.title || null },
            xAxis: { categories: data.categories },
            yAxis: { title: { text: opts.yTitle || null }, min: 0, allowDecimals: false },
            legend: { enabled: data.series && data.series.length > 1 },
            plotOptions: { column: { borderRadius: 3 }, bar: { borderRadius: 3 } },
            series: data.series
        });
    }

    function donut(id, points, opts) {
        opts = opts || {};
        if (!document.getElementById(id)) { return null; }
        return H.chart(id, {
            chart: { type: 'pie', height: opts.height || 260 },
            title: { text: opts.title || null },
            plotOptions: { pie: { innerSize: opts.innerSize || '62%', dataLabels: { enabled: true, format: '{point.name}: {point.y}' } } },
            series: [{ name: opts.name || 'Count', data: points }]
        });
    }

    win.AdminCharts = { colors: colors, palette: palette, line: line, column: column, donut: donut, applyTheme: applyTheme };

    // Re-theme when the user flips the floating dark/light toggle (owned by main.js).
    var toggle = document.getElementById('theme-toggle');
    if (toggle) {
        toggle.addEventListener('click', function () {
            // main.js toggles the class; let it settle, then re-apply + redraw.
            setTimeout(function () {
                applyTheme();
                // setOptions only affects charts created afterwards, so push the new text
                // colour into every live chart explicitly (axes, legend, title, data labels).
                var tc = textColor();
                H.charts.forEach(function (c) {
                    if (!c) { return; }
                    c.update({
                        title: { style: { color: tc } },
                        subtitle: { style: { color: tc } },
                        xAxis: { labels: { style: { color: tc } }, title: { style: { color: tc } } },
                        yAxis: { labels: { style: { color: tc } }, title: { style: { color: tc } } },
                        legend: { itemStyle: { color: tc } },
                        plotOptions: { pie: { dataLabels: { style: { color: tc } } } }
                    }, true, true);
                });
            }, 60);
        });
    }
})();
