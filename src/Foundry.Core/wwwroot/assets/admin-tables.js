/*
  admin-tables.js  -  one generic DataTables initialiser for the whole admin area.
  Any <table data-admin-table> inside a .dt-admin wrapper becomes a sortable,
  searchable, responsive table. Configure per-table via data-* attributes:

    data-admin-table              marks the table for init
    data-order-col="N"            default sort column index (0-based)
    data-order-dir="desc|asc"     default sort direction (default: desc)
    data-page-length="N"          rows per page (default: 10)
    data-empty="text"             empty-table message
    <th class="dt-nosort">        column that must not be orderable (actions, etc.)

  Default sort is newest-first: point data-order-col at the date column and leave
  data-order-dir at its default. Also wires whole-row click-through for any
  <tr data-href="/url"> (clicks on links/buttons/inputs still work normally).
*/
(function () {
    function initTables() {
        if (typeof jQuery === 'undefined' || !jQuery.fn || !jQuery.fn.DataTable) { return; }
        jQuery('table[data-admin-table]').each(function () {
            var $t = jQuery(this);
            if (jQuery.fn.dataTable.isDataTable(this)) { return; }
            // Strip any server-rendered empty-state placeholder row (a single cell that spans all
            // columns, e.g. <tr><td colspan="N">No records</td></tr>). DataTables would otherwise parse
            // that one cell as "row 0" and throw "Requested unknown parameter '1' for row 0, column 1"
            // (tn/4) on every empty table. With it removed, DataTables shows its own emptyTable message.
            $t.children('tbody').children('tr').each(function () {
                var cells = this.children;
                if (cells.length === 1 && cells[0].hasAttribute('colspan')) {
                    this.parentNode.removeChild(this);
                }
            });
            var orderCol = $t.data('order-col');
            var orderDir = ($t.data('order-dir') || 'desc').toString();
            var opts = {
                // NB: do NOT enable scrollX together with responsive  -  DataTables wraps the
                // table in a scroll container that Responsive cannot measure, which collapses
                // column widths and leaves every admin table rendering broken. The views wrap
                // each table in `.overflow-x-auto`, so horizontal overflow is handled in CSS
                // and Responsive owns column collapse on narrow viewports.
                responsive: true,
                paging: true,
                pageLength: parseInt($t.data('page-length'), 10) || 10,
                lengthMenu: [[10, 25, 50, 100, -1], [10, 25, 50, 100, 'All']],
                searching: true,
                ordering: true,
                autoWidth: false,
                columnDefs: [{ targets: 'dt-nosort', orderable: false }],
                language: {
                    search: 'Filter:',
                    emptyTable: ($t.data('empty') || 'No records.').toString()
                }
            };
            if (orderCol !== undefined && orderCol !== null && orderCol !== '') {
                opts.order = [[parseInt(orderCol, 10), orderDir]];
            }
            $t.DataTable(opts);
        });
    }

    function initRowLinks() {
        document.addEventListener('click', function (e) {
            var row = e.target.closest('tr[data-href]');
            if (!row) { return; }
            // Let genuinely interactive elements handle their own clicks.
            if (e.target.closest('a, button, input, select, textarea, label, code, .dt-control')) { return; }
            var url = row.getAttribute('data-href');
            if (url) { window.location.href = url; }
        });
    }

    if (document.readyState === 'loading') {
        document.addEventListener('DOMContentLoaded', function () { initTables(); initRowLinks(); });
    } else {
        initTables();
        initRowLinks();
    }
})();
