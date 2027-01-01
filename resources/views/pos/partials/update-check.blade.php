{{-- POS update check (29 Dec): an open POS screen learns when the POS
     screen files changed on the server and offers a refresh. It never
     reloads by itself, so an order being typed is never lost. --}}
<div id="pos-update-banner" class="d-none" role="alert"
     style="position:fixed;top:0;left:0;right:0;z-index:20000;background:#fff3cd;border-bottom:2px solid #f0ad4e;color:#664d03;padding:8px 14px;display:flex;align-items:center;justify-content:center;gap:12px;font-size:14px;box-shadow:0 2px 6px rgba(0,0,0,.15)">
    <span><strong>{{ __('A new version of the POS is ready.') }}</strong> {{ __('Finish what you are doing, then refresh.') }}</span>
    <button type="button" id="pos-update-refresh" class="btn btn-sm btn-warning">{{ __('Refresh now') }}</button>
    <button type="button" id="pos-update-later" class="btn btn-sm btn-link text-muted">{{ __('Later') }}</button>
</div>
<script>
    (function () {
        var loadedVersion = @json(\App\Http\Controllers\PosController::posAppVersion());
        var versionUrl = @json(route('pos.app-version'));
        var snoozeUntil = 0;
        function showBanner() {
            if (Date.now() < snoozeUntil) { return; }
            var b = document.getElementById('pos-update-banner');
            if (b) { b.classList.remove('d-none'); b.style.display = 'flex'; }
        }
        function check() {
            if (!loadedVersion || !window.fetch || (navigator.onLine === false)) { return; }
            fetch(versionUrl + '?t=' + Date.now(), { credentials: 'same-origin', cache: 'no-store', headers: { 'X-Requested-With': 'XMLHttpRequest' } })
                .then(function (r) { return r.ok ? r.json() : null; })
                .then(function (d) { if (d && d.v && d.v !== loadedVersion) { showBanner(); } })
                .catch(function () {});
        }
        document.addEventListener('click', function (e) {
            if (e.target && e.target.id === 'pos-update-refresh') { window.location.reload(); }
            if (e.target && e.target.id === 'pos-update-later') {
                snoozeUntil = Date.now() + 10 * 60 * 1000;
                var b = document.getElementById('pos-update-banner');
                if (b) { b.classList.add('d-none'); b.style.display = 'none'; }
            }
        });
        setInterval(check, 120000);
        window.addEventListener('focus', check);
        setTimeout(check, 15000);
    })();
</script>