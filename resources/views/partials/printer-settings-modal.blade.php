{{-- Global Printer Settings (header). Only for users with the "manage printers" permission. --}}
@php
    $printerBranches = collect();
    $printerDefaultBranchId = null;
    if (isset($posPrinterBranches) && $posPrinterBranches instanceof \Illuminate\Support\Collection && $posPrinterBranches->isNotEmpty()) {
        $printerBranches = $posPrinterBranches;
        $printerDefaultBranchId = optional($printerBranches->first())->id;
    } elseif (\Auth::check()) {
        $selectionIds = \Auth::user()->branchesForSelection()->pluck('id')->all();
        $printerBranches = \App\Models\Branch::where('created_by', \Auth::user()->creatorId())
            ->where('is_active', true)
            ->where('pos_type', \App\Models\Branch::POS_TYPE_RESTAURANT)
            ->whereIn('id', $selectionIds ?: [0])
            ->orderBy('name')
            ->get();
        $activeBranchId = \Auth::user()->activeBranchContextId();
        $printerDefaultBranchId = $printerBranches->contains('id', $activeBranchId)
            ? $activeBranchId
            : optional($printerBranches->first())->id;
    }
@endphp

<div class="modal fade" id="printerSettingsModal" tabindex="-1" aria-labelledby="printerSettingsModalLabel" aria-hidden="true">
    <div class="modal-dialog">
        <div class="modal-content">
            <div class="modal-header">
                <h5 class="modal-title" id="printerSettingsModalLabel">{{ __('Printer Settings') }}</h5>
                <button type="button" class="btn-close" data-bs-dismiss="modal" aria-label="{{ __('Close') }}"></button>
            </div>
            <div class="modal-body">
                @php($printerAgentDownload = \App\Services\PosPrinterAgentService::agentDownload())
                <div class="mb-3 p-2 border rounded bg-light">
                    <div class="d-flex align-items-center justify-content-between gap-2 flex-wrap">
                        <span class="fw-semibold">{{ __('Printer Agent Status') }}</span>
                        <div class="d-flex align-items-center gap-2">
                            <span id="printer-settings-agent-status-badge" class="badge bg-secondary">{{ __('Checking…') }}</span>
                            <a href="{{ $printerAgentDownload['url'] }}"
                               class="btn btn-sm btn-outline-success"
                               download="PosPrinterAgent-Setup-{{ $printerAgentDownload['version'] }}.msi">
                                <i class="ti ti-download me-1"></i>{{ __('pos.download_print_agent') }}
                                @if ($printerAgentDownload['version'])
                                    <span class="ms-1 small">v{{ $printerAgentDownload['version'] }}</span>
                                @endif
                            </a>
                        </div>
                    </div>
                    <div id="printer-settings-agent-detail" class="small text-muted mt-1"></div>
                </div>
                <p class="text-muted small mb-3">
                    {{ __('pos.download_print_agent_help') }}
                </p>
                <div class="mb-3">
                    <label class="form-label" for="printer-settings-branch">{{ __('Branch') }}</label>
                    <select id="printer-settings-branch" class="form-select">
                        @foreach ($printerBranches as $printerBranch)
                            <option value="{{ $printerBranch->id }}" @selected((int) $printerDefaultBranchId === (int) $printerBranch->id)>{{ $printerBranch->name }}</option>
                        @endforeach
                    </select>
                </div>
                <div class="mb-3">
                    <label class="form-label" for="printer-settings-kitchen">{{ __('Kitchen Printer') }}</label>
                    <div class="input-group">
                        <select id="printer-settings-kitchen" class="form-select">
                            <option value="">{{ __('Select printer') }}</option>
                        </select>
                        <button type="button" class="btn btn-outline-primary printer-settings-test-btn" data-zone="kitchen" data-target="#printer-settings-kitchen">
                            <i class="ti ti-printer me-1"></i>{{ __('Test') }}
                        </button>
                    </div>
                </div>
                <div class="mb-3">
                    <label class="form-label" for="printer-settings-bar">{{ __('Bar Printer') }}</label>
                    <div class="input-group">
                        <select id="printer-settings-bar" class="form-select">
                            <option value="">{{ __('Select printer') }}</option>
                        </select>
                        <button type="button" class="btn btn-outline-primary printer-settings-test-btn" data-zone="bar" data-target="#printer-settings-bar">
                            <i class="ti ti-printer me-1"></i>{{ __('Test') }}
                        </button>
                    </div>
                </div>
                <div class="mb-3">
                    <label class="form-label" for="printer-settings-default">{{ __('Default Printer for Other Prints') }}</label>
                    <div class="input-group">
                        <select id="printer-settings-default" class="form-select">
                            <option value="">{{ __('Select printer') }}</option>
                        </select>
                        <button type="button" class="btn btn-outline-primary printer-settings-test-btn" data-zone="receipt" data-target="#printer-settings-default">
                            <i class="ti ti-printer me-1"></i>{{ __('Test') }}
                        </button>
                    </div>
                    <small class="text-muted">{{ __('Used for bills, invoices, receipts, and other non-kitchen/bar prints via the Print Agent.') }}</small>
                </div>
                <div class="mb-3 form-check form-switch">
                    <input class="form-check-input" type="checkbox" role="switch" id="printer-settings-use-agent" value="1">
                    <label class="form-check-label" for="printer-settings-use-agent">{{ __('pos.use_print_agent_for_invoice') }}</label>
                    <div class="form-text">{{ __('pos.use_print_agent_for_invoice_help') }}</div>
                </div>
                <div class="mb-3 form-check form-switch">
                    <input class="form-check-input" type="checkbox" role="switch" id="printer-settings-save-image" value="1">
                    <label class="form-check-label" for="printer-settings-save-image">{{ __('pos.save_image_when_offline') }}</label>
                    <div class="form-text">{{ __('pos.save_image_when_offline_help') }}</div>
                </div>
                <div id="printer-settings-empty" class="alert alert-warning d-none mb-0">
                    {{ __('Install and start the printer agent to sync printers. Until then, browser printing remains available as a fallback.') }}
                </div>
            </div>
            <div class="modal-footer">
                <button type="button" class="btn btn-secondary" data-bs-dismiss="modal">{{ __('Cancel') }}</button>
                <button type="button" class="btn btn-primary" id="printer-settings-save-btn">
                    <i class="ti ti-device-floppy me-1"></i>{{ __('Save') }}
                </button>
            </div>
        </div>
    </div>
</div>

<script>
    // Run on DOMContentLoaded: on admin pages jQuery is loaded by the footer
    // AFTER this partial, so executing immediately would fail with
    // "$ is not defined" and no click handler would ever bind.
    document.addEventListener('DOMContentLoaded', function () {
        var printerSettingsStatusTimer = null;

        function fillPrinterSelect($select, printers, selectedId) {
            var placeholder = '{{ __("Select printer") }}';
            $select.empty().append($('<option></option>').val('').text(placeholder));
            (printers || []).forEach(function (p) {
                var label = p.display_name || p.system_name || ('#' + p.id);
                var $opt = $('<option></option>').val(p.id).text(label);
                if (selectedId && parseInt(selectedId, 10) === parseInt(p.id, 10)) {
                    $opt.prop('selected', true);
                }
                $select.append($opt);
            });
        }

        function agentAgo(seconds) {
            if (seconds === null || seconds === undefined) {
                return '';
            }
            if (seconds < 60) {
                return seconds + ' {{ __("s ago") }}';
            }
            if (seconds < 3600) {
                return Math.floor(seconds / 60) + ' {{ __("min ago") }}';
            }
            if (seconds < 86400) {
                return Math.floor(seconds / 3600) + ' {{ __("h ago") }}';
            }
            return Math.floor(seconds / 86400) + ' {{ __("days ago") }}';
        }

        function agentText(value) {
            return $('<span></span>').text(value || '').html();
        }

        // agent: null = still checking; otherwise the "agent" object of agent-status / agent-printers.
        function setAgentBadge(agent) {
            var $badge = $('#printer-settings-agent-status-badge');
            var $detail = $('#printer-settings-agent-detail');
            $badge.removeClass('bg-secondary bg-success bg-danger bg-warning text-dark');
            if (agent === null) {
                $badge.addClass('bg-secondary').text('{{ __("Checking…") }}');
                return;
            }
            agent = agent || {};
            var parts = [];
            if (agent.online) {
                $badge.addClass('bg-success').text('{{ __("Online") }}');
                if (agent.machine_name) {
                    parts.push('<i class="ti ti-device-desktop"></i> ' + agentText(agent.machine_name));
                }
                if (agent.agent_version) {
                    parts.push('v' + agentText(agent.agent_version));
                }
                parts.push('{{ __("last seen") }} ' + agentAgo(agent.seconds_ago));
            } else {
                $badge.addClass('bg-danger').text('{{ __("Offline") }}');
                if (agent.online_elsewhere) {
                    parts.push('<span class="text-danger">' + '{{ __("The agent is running for another branch:") }}' + ' <b>'
                        + agentText(agent.online_elsewhere.branch_name || ('#' + agent.online_elsewhere.branch_id)) + '</b>'
                        + (agent.online_elsewhere.machine_name ? ' (' + agentText(agent.online_elsewhere.machine_name) + ')' : '')
                        + '. ' + '{{ __("Pick this branch in the agent window.") }}' + '</span>');
                } else if (agent.seconds_ago !== null && agent.seconds_ago !== undefined) {
                    parts.push('{{ __("Not running on any PC. Last seen") }} ' + agentAgo(agent.seconds_ago)
                        + (agent.machine_name ? ' (' + agentText(agent.machine_name) + ')' : '') + '.');
                } else {
                    parts.push('{{ __("No agent has connected to this branch yet.") }}');
                }
            }
            if (agent.update_available && agent.latest_version) {
                parts.push('<span class="badge bg-warning text-dark">' + '{{ __("Update available") }}' + ': v' + agentText(agent.latest_version) + '</span>');
            }
            $detail.html(parts.join(' · '));
        }

        function currentBranchId() {
            return $('#printer-settings-branch').val() || '';
        }

        function printerSettingsCsrf() {
            var meta = document.querySelector('meta[name="csrf-token"]');
            return meta ? (meta.getAttribute('content') || '') : '';
        }

        function printerSettingsToast(title, message, type) {
            if (typeof show_toastr === 'function') {
                try {
                    show_toastr(title, message, type);
                    return;
                } catch (e) { /* fall through to alert */ }
            }
            alert(message);
        }

        function printerSettingsErrorMessage(xhr) {
            if (xhr && xhr.status === 419) {
                return '{{ __("Session expired. Please refresh the page and try again.") }}';
            }
            return (xhr && xhr.responseJSON && xhr.responseJSON.error) ? xhr.responseJSON.error : '{{ __("Error") }}';
        }

        function refreshAgentStatus() {
            var branchId = currentBranchId();
            if (!branchId) {
                setAgentBadge({ online: false });
                return;
            }
            $.ajax({
                url: '{{ route("pos.restaurant.agent-status") }}',
                type: 'GET',
                data: { branch_id: branchId },
                success: function (res) {
                    setAgentBadge((res && res.agent) ? res.agent : { online: false });
                },
                error: function () {
                    setAgentBadge({ online: false });
                }
            });
        }

        function startStatusPolling() {
            stopStatusPolling();
            refreshAgentStatus();
            printerSettingsStatusTimer = setInterval(refreshAgentStatus, 2000);
        }

        function stopStatusPolling() {
            if (printerSettingsStatusTimer) {
                clearInterval(printerSettingsStatusTimer);
                printerSettingsStatusTimer = null;
            }
        }

        function loadPrinterSettings() {
            var branchId = currentBranchId();
            if (!branchId) {
                $('#printer-settings-empty').removeClass('d-none');
                return;
            }
            setAgentBadge(null);
            $.ajax({
                url: '{{ route("pos.restaurant.agent-printers") }}',
                type: 'GET',
                data: { branch_id: branchId },
                success: function (res) {
                    var printers = (res && res.printers) ? res.printers : [];
                    var config = (res && res.config) ? res.config : {};
                    fillPrinterSelect($('#printer-settings-kitchen'), printers, config.kitchen_printer_id || null);
                    fillPrinterSelect($('#printer-settings-bar'), printers, config.bar_printer_id || null);
                    fillPrinterSelect($('#printer-settings-default'), printers, config.default_printer_id || null);
                    $('#printer-settings-use-agent').prop('checked', !!config.use_print_agent_for_invoice);
                    $('#printer-settings-save-image').prop('checked', !!config.save_image_when_offline);
                    $('#printer-settings-empty').toggleClass('d-none', printers.length > 0);
                    setAgentBadge((res && res.agent) ? res.agent : { online: false });
                    startStatusPolling();
                },
                error: function (xhr) {
                    printerSettingsToast('{{ __("Error") }}', printerSettingsErrorMessage(xhr), 'error');
                }
            });
        }

        $(document).on('click', '#global-printer-settings-btn', function () {
            // On the standalone restaurant POS, open settings for the branch
            // currently selected in POS instead of the modal default.
            var posBranchId = $('#pos-restaurant-branch').val();
            if (posBranchId && $('#printer-settings-branch option[value="' + posBranchId + '"]').length) {
                $('#printer-settings-branch').val(posBranchId);
            }
            loadPrinterSettings();
            var modalEl = document.getElementById('printerSettingsModal');
            if (modalEl && typeof bootstrap !== 'undefined' && bootstrap.Modal) {
                bootstrap.Modal.getOrCreateInstance(modalEl).show();
            } else {
                $('#printerSettingsModal').modal('show');
            }
        });

        $(document).on('change', '#printer-settings-branch', function () {
            loadPrinterSettings();
        });

        $(document).on('hidden.bs.modal', '#printerSettingsModal', function () {
            stopStatusPolling();
        });

        $(document).on('click', '.printer-settings-test-btn', function () {
            var $btn = $(this);
            var zone = $btn.data('zone');
            var $select = $($btn.data('target'));
            var printerId = $select.val() || '';
            var branchId = currentBranchId();
            if (!branchId) {
                printerSettingsToast('{{ __("Error") }}', '{{ __("Please select a branch.") }}', 'error');
                return;
            }
            if (!printerId) {
                printerSettingsToast('{{ __("Error") }}', '{{ __("Select a printer first.") }}', 'error');
                return;
            }
            var originalHtml = $btn.html();
            $btn.prop('disabled', true).html('{{ __("Sending...") }}');
            $.ajax({
                url: '{{ route("pos.restaurant.test-print") }}',
                type: 'POST',
                headers: {
                    'X-CSRF-TOKEN': printerSettingsCsrf()
                },
                data: {
                    branch_id: branchId,
                    zone: zone,
                    printer_id: printerId
                },
                success: function (res) {
                    var printerLabel = $select.find('option:selected').text();
                    if (res && res.agent_online) {
                        printerSettingsToast('{{ __("Success") }}', '{{ __("Test print sent to") }} ' + printerLabel + '. {{ __("Check the printer.") }}', 'success');
                    } else {
                        printerSettingsToast('{{ __("Success") }}', '{{ __("Test print queued for") }} ' + printerLabel + '. {{ __("The agent is offline — it will print when the agent connects.") }}', 'success');
                    }
                },
                error: function (xhr) {
                    printerSettingsToast('{{ __("Error") }}', printerSettingsErrorMessage(xhr), 'error');
                },
                complete: function () {
                    $btn.prop('disabled', false).html(originalHtml);
                }
            });
        });

        $(document).on('click', '#printer-settings-save-btn', function () {
            var branchId = currentBranchId();
            if (!branchId) {
                printerSettingsToast('{{ __("Error") }}', '{{ __("Please select a branch.") }}', 'error');
                return;
            }
            var $btn = $(this);
            $btn.prop('disabled', true);
            $.ajax({
                url: '{{ route("pos.restaurant.print-config") }}',
                type: 'POST',
                headers: {
                    'X-CSRF-TOKEN': printerSettingsCsrf()
                },
                data: {
                    branch_id: branchId,
                    kitchen_printer_id: $('#printer-settings-kitchen').val() || '',
                    bar_printer_id: $('#printer-settings-bar').val() || '',
                    default_printer_id: $('#printer-settings-default').val() || '',
                    use_print_agent_for_invoice: $('#printer-settings-use-agent').is(':checked') ? 1 : 0,
                    save_image_when_offline: $('#printer-settings-save-image').is(':checked') ? 1 : 0
                },
                success: function (res) {
                    printerSettingsToast('{{ __("Success") }}', (res && res.message) ? res.message : '{{ __("Printer configuration saved.") }}', 'success');
                    var modalEl = document.getElementById('printerSettingsModal');
                    if (modalEl && typeof bootstrap !== 'undefined' && bootstrap.Modal) {
                        bootstrap.Modal.getOrCreateInstance(modalEl).hide();
                    } else {
                        $('#printerSettingsModal').modal('hide');
                    }
                },
                error: function (xhr) {
                    printerSettingsToast('{{ __("Error") }}', printerSettingsErrorMessage(xhr), 'error');
                },
                complete: function () {
                    $btn.prop('disabled', false);
                }
            });
        });
    });
</script>
