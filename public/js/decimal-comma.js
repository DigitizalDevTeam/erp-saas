/*
 * Decimal comma in number fields (Danilo point 4a, 28 Dec 2026).
 * Browsers either refuse "3333,50" in a number field or silently drop the
 * comma (3333,50 -> 333350). Here a typed comma becomes a dot, and a pasted
 * "3.333,50" / "3333,50" becomes 3333.50. Works for popups too (delegated).
 */
(function () {
    if (window.__decimalCommaLoaded) { return; }
    window.__decimalCommaLoaded = true;

    function isNumberField(el) {
        return el && el.tagName === 'INPUT' && el.type === 'number';
    }

    function normalise(text) {
        var t = String(text).replace(/[\s\u00a0]/g, '');
        if (t.indexOf(',') > -1) {
            if (t.indexOf('.') > -1) { t = t.replace(/\./g, ''); }
            t = t.replace(/,/g, '.');
        }
        return t;
    }

    document.addEventListener('keydown', function (e) {
        var el = e.target;
        if (!isNumberField(el) || e.key !== ',') { return; }
        e.preventDefault();
        if (String(el.value).indexOf('.') > -1) { return; }
        document.execCommand('insertText', false, '.');
    }, true);

    document.addEventListener('paste', function (e) {
        var el = e.target;
        if (!isNumberField(el)) { return; }
        var data = e.clipboardData || window.clipboardData;
        if (!data) { return; }
        var text = data.getData('text');
        if (text.indexOf(',') < 0 && !/\s/.test(text)) { return; }
        e.preventDefault();
        el.value = normalise(text);
        el.dispatchEvent(new Event('input', { bubbles: true }));
        el.dispatchEvent(new Event('change', { bubbles: true }));
        if (window.jQuery) { window.jQuery(el).trigger('keyup'); }
    }, true);
})();
