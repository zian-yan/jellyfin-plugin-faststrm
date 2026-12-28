        var seconds = parseInt(value, 10);
        if (isNaN(seconds)) {
            return 5;
        }
        return Math.min(3600, Math.max(0, seconds));
    }

    function clampConcurrency(value) {
        var limit = parseInt(value, 10);
        if (isNaN(limit)) {
            return 1;
        }
        return Math.min(16, Math.max(1, limit));
    }

    function clampRemoteSizeTimeout(value) {
        var seconds = parseInt(value, 10);
        if (isNaN(seconds)) {
            return 10;
        }
        return Math.min(60, Math.max(1, seconds));
    }

    function clampIsoProbeTimeout(value) {
        var seconds = parseInt(value, 10);
        if (isNaN(seconds)) {
            return 120;
        }
        return Math.min(600, Math.max(15, seconds));
    }

    function clampIsoProbeMaxDownload(value) {
        var megabytes = parseInt(value, 10);
        if (isNaN(megabytes)) {
            return 16;
        }
        return Math.min(256, Math.max(4, megabytes));
    }

    function clampStrmRedirectTimeout(value) {
        var seconds = parseInt(value, 10);
        if (isNaN(seconds)) {
            return 3;
        }
        return Math.min(10, Math.max(1, seconds));
    }

    function parseNonNegativeInt(value, max) {
        var parsed = parseInt(value, 10);
        if (isNaN(parsed) || parsed < 0) {
            return 0;
        }
        return Math.min(max, parsed);
    }

    function clampProbeIntervalMs(value) {
        return parseNonNegativeInt(value, 60000);
    }

    function clampProbeBatchSize(value) {
        return parseNonNegativeInt(value, 2000);
    }

    function clampProbeBatchPauseSeconds(value) {
        return parseNonNegativeInt(value, 3600);
    }

    function policyKey(userId) {
        return String(userId).toLowerCase();
    }

    function normalizeGuidList(list, max) {
        var result = [];
        var seen = {};
        if (!Array.isArray(list)) {
            return result;
        }

        list.forEach(function (value) {
            if (result.length >= max) {
                return;
            }

            var id = String(value || '').replace(/^\{|\}$/g, '').toLowerCase();
            if (seen[id] || !/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/.test(id)) {
                return;
            }

            seen[id] = true;
            result.push(id);
        });

        return result;
    }

    function normalizeStrmPathAllowedUserIds(list) {
        return normalizeGuidList(list, MAX_STRM_PATH_ALLOWED_USERS);
    }

    function updateUnprobedPlaybackState() {
        var instantPlayback = chkSkipProbeForUnprobed.checked;
        var backgroundProbe = instantPlayback && selectUnprobedPlaybackMode.value === 'Background';

        selectUnprobedPlaybackMode.disabled = !instantPlayback;
        txtBackgroundProbeDelay.disabled = !backgroundProbe;
        chkCancelProbeOnPlaybackStop.disabled = !backgroundProbe;
        backgroundProbeDelayContainer.style.opacity = backgroundProbe ? '1' : '0.5';
        cancelProbeOnStopContainer.style.opacity = backgroundProbe ? '1' : '0.5';
    }

    function updateLiveTvDirectPlayState() {
        var enabled = chkEnableLiveTvDirectPlay.checked;

        txtLiveTvDirectPlayClientBlacklist.disabled = !enabled;
        chkLiveTvDirectPlayIncludeManifest.disabled = !enabled;
        chkLiveTvDirectPlayWebCompat.disabled = !enabled;
        liveTvDirectPlayOptions.style.opacity = enabled ? '1' : '0.5';
    }

    function updateIsoProbeState() {
        var enabled = chkEnableIsoProbe.checked;

        txtIsoProbeTimeout.disabled = !enabled;
        txtIsoProbeMaxDownload.disabled = !enabled;
        if (isoProbeOptions) {
            isoProbeOptions.style.opacity = enabled ? '1' : '0.55';
        }
    }

    function activateTab(name, focusTab) {
        var target = name || 'general';
        var matched = false;
        for (var i = 0; i < tabPanels.length; i++) {
            var panel = tabPanels[i];
            var active = panel.getAttribute('data-panel') === target;
            panel.hidden = !active;
            if (active) {
                panel.classList.add('is-active');
                matched = true;
            } else {
                panel.classList.remove('is-active');
            }
        }

        if (!matched) {
            return;
        }

        currentTab = target;
        for (var j = 0; j < tabButtons.length; j++) {
            var button = tabButtons[j];
            var selected = button.getAttribute('data-tab') === target;
            button.classList.toggle('is-active', selected);
            button.setAttribute('aria-selected', selected ? 'true' : 'false');
            button.tabIndex = selected ? 0 : -1;
            if (selected && focusTab) {
                button.focus();
            }
        }
    }

    function setSaveStatus(message, type) {
        if (!lblSaveStatus) {
            return;
        }

        if (saveStatusTimer) {
            clearTimeout(saveStatusTimer);
            saveStatusTimer = null;
        }

        lblSaveStatus.textContent = message || '';
        lblSaveStatus.className = 'fsrm-save-status' + (type ? ' is-' + type : '');

        if (type === 'success' && message) {
            saveStatusTimer = setTimeout(function () {
                saveStatusTimer = null;
                if (lblSaveStatus.textContent === message) {
                    lblSaveStatus.textContent = '';
                    lblSaveStatus.className = 'fsrm-save-status';
                }
            }, 3000);
        }
    }

    function findFieldHost(input) {
        if (!input) {
            return null;
        }
        return input.closest('.fsrm-field') || input.closest('.fsrm-policy-cell') || input.closest('.inputContainer');
    }

    function setFieldError(input, message) {
        var host = findFieldHost(input);
        if (!host) {
            return;
        }

        host.classList.add('is-invalid');
        var err = host.querySelector('.fsrm-error');
        if (!err) {
            err = document.createElement('div');
            err.className = 'fsrm-error';
            err.setAttribute('role', 'alert');
            host.appendChild(err);
        }
        err.textContent = message;
        input.setAttribute('aria-invalid', 'true');
    }

    function clearFieldError(input) {
        var host = findFieldHost(input);
        if (!host) {
            return;
        }

        host.classList.remove('is-invalid');
        var err = host.querySelector('.fsrm-error');
        if (err) {
            err.textContent = '';
        }
        input.removeAttribute('aria-invalid');
    }

    function getFieldLabel(input) {
        var key = input.getAttribute('data-label-key');
        if (!key && input.id) {
            var label = view.querySelector('label[for="' + input.id + '"]');
            if (label) {
                key = label.getAttribute('data-i18n');
            }
        }
        return key ? t(key) : '';
    }

    function allowsEmptyValue(input) {
        return input.id === 'txtAddUserPolicyDelay' || input.classList.contains('fsrm-policy-delay');
    }

    function validateNumberInput(input) {
        clearFieldError(input);
        if (input.disabled) {
            return true;
        }

        var raw = String(input.value).trim();
        if (raw === '' && allowsEmptyValue(input)) {
            return true;
        }

        var min = parseInt(input.getAttribute('min'), 10);
        var max = parseInt(input.getAttribute('max'), 10);
        var label = getFieldLabel(input);

        if (raw === '' || !/^\d+$/.test(raw)) {
            setFieldError(input, t('error.number', label, min, max));
            return false;
        }

        var value = parseInt(raw, 10);
        if (value < min || value > max) {
            setFieldError(input, t('error.range', label, min, max));
            return false;
        }

        return true;
    }

    function validateRewritesInput() {
        var input = txtStrmDirectRedirectUrlRewrites;
        clearFieldError(input);
        if (input.disabled) {
            return true;
        }

        var lines = String(input.value).split(/\r?\n/);
        for (var i = 0; i < lines.length; i++) {
            var line = lines[i].trim();
            if (!line) {
                continue;
            }
            var arrow = line.indexOf('=>');
            if (arrow <= 0 || !line.substring(arrow + 2).trim()) {
                setFieldError(input, t('error.rewrites', i + 1));
                return false;
            }
        }
        return true;
    }

    function validateForm() {
        var firstInvalid = null;
        var inputs = form.querySelectorAll('input[type="number"]');
        for (var i = 0; i < inputs.length; i++) {
            var input = inputs[i];
            if (!validateNumberInput(input) && !firstInvalid) {
                firstInvalid = input;
            }
        }

        if (!validateRewritesInput() && !firstInvalid) {
            firstInvalid = txtStrmDirectRedirectUrlRewrites;
        }

        return firstInvalid;
    }

    function focusInvalidField(input) {
        if (!input) {
            return;
        }

        var panel = input.closest('.fsrm-tab-panel');
        if (panel) {
            activateTab(panel.getAttribute('data-panel'));
        }

        if (typeof input.scrollIntoView === 'function') {
            try {
                input.scrollIntoView({ block: 'center', behavior: 'smooth' });
            } catch (e) {
                input.scrollIntoView();
            }
        }
        try {
            input.focus({ preventScroll: true });
        } catch (e2) {
            input.focus();
        }
    }

    function updateStrmDirectRedirectState() {
        var enabled = chkEnableStrmDirectRedirect.checked;
        var follow = enabled && chkStrmDirectRedirectFollow302.checked;

        txtStrmDirectRedirectClientBlacklist.disabled = !enabled;
        chkStrmDirectRedirectFollow302.disabled = !enabled;
        txtStrmDirectRedirectTimeout.disabled = !follow;
        txtStrmDirectRedirectLibraryPrefixes.disabled = !enabled;
        txtStrmDirectRedirectUrlRewrites.disabled = !enabled;
        chkStrmDirectRedirectIncludeAudio.disabled = !enabled;
        chkStrmDirectRedirectIncludeManifest.disabled = !enabled;
        chkStrmDirectRedirectRequireRange.disabled = !follow;
        chkStrmDirectRedirectPublishResolvedUrl.disabled = !enabled;
        chkStrmDirectRedirectProxy.disabled = !enabled;
        chkStrmDirectRedirectRequireStatic.disabled = !enabled;
        strmDirectRedirectOptions.style.opacity = enabled ? '1' : '0.5';
    }

    function findUserName(userId) {
        var key = policyKey(userId);
        for (var i = 0; i < users.length; i++) {
            if (policyKey(users[i].Id) === key) {
                return users[i].Name;
            }
        }

        return users.length
            ? t('userPolicy.deletedUser', String(userId).substring(0, 8))
            : String(userId).substring(0, 8);
    }

    function updatePolicySummary() {
        var configured = 0;
        for (var i = 0; i < userPolicies.length; i++) {
            if (userPolicies[i].Mode !== 'Inherit') {
                configured++;
            }
        }

        var inherited = Math.max(0, users.length - configured);
        lblUserPolicySummary.textContent = t('userPolicy.summary', configured, inherited);
    }

    function syncRowState(policy, modeSelect, delayInput) {
        var background = policy.Mode === 'InstantBackgroundProbe';
        delayInput.disabled = !background;
        delayInput.style.opacity = background ? '1' : '0.45';
        modeSelect.title = policyModeLabels[policy.Mode] || '';

        if (!background) {
            delayInput.value = '';
            clearFieldError(delayInput);
        }
    }

    function createPolicyRow(policy) {
        var row = document.createElement('div');
        row.className = 'fsrm-policy-row';

        var nameCell = document.createElement('div');
        nameCell.className = 'fsrm-policy-name';
        nameCell.textContent = findUserName(policy.UserId);
        nameCell.title = String(policy.UserId);

        var modeSelect = document.createElement('select');
        modeSelect.className = 'emby-select fsrm-control fsrm-control-sm';
        modeSelect.style.cssText = 'margin: 0;';
        policyModeOrder.forEach(function (mode) {
            var option = document.createElement('option');
            option.value = mode;
            option.textContent = policyModeLabels[mode];
            modeSelect.appendChild(option);
        });
        modeSelect.value = policyModeLabels[policy.Mode] ? policy.Mode : 'Inherit';

        var delayCell = document.createElement('div');
        delayCell.className = 'fsrm-policy-cell fsrm-field';

        var delayInput = document.createElement('input');
        delayInput.type = 'number';
        delayInput.min = '0';
        delayInput.max = '3600';
        delayInput.step = '1';
        delayInput.className = 'emby-input fsrm-control fsrm-control-sm fsrm-policy-delay';
        delayInput.style.cssText = 'margin: 0;';
        delayInput.setAttribute('data-label-key', 'config.backgroundDelay');
        delayInput.setAttribute('aria-label', t('config.backgroundDelay'));
        delayInput.placeholder = t('userPolicy.inheritGlobal', globalDelaySeconds);
        delayInput.value = policy.BackgroundProbeDelaySeconds === null
            || policy.BackgroundProbeDelaySeconds === undefined
            ? ''
            : String(policy.BackgroundProbeDelaySeconds);
        delayCell.appendChild(delayInput);

        var removeBtn = document.createElement('button');
        removeBtn.type = 'button';
        removeBtn.className = 'raised fsrm-row-remove';
        removeBtn.textContent = t('userPolicy.remove');

        modeSelect.addEventListener('change', function () {
            policy.Mode = modeSelect.value;
            if (policy.Mode !== 'InstantBackgroundProbe') {
                policy.BackgroundProbeDelaySeconds = null;
            }
            syncRowState(policy, modeSelect, delayInput);
            updatePolicySummary();
        });

        delayInput.addEventListener('change', function () {
            if (delayInput.value.trim() === '') {
                clearFieldError(delayInput);
                policy.BackgroundProbeDelaySeconds = null;
                return;
            }

            if (!validateNumberInput(delayInput)) {
                return;
            }

            policy.BackgroundProbeDelaySeconds = clampDelaySeconds(delayInput.value);
            delayInput.value = String(policy.BackgroundProbeDelaySeconds);
        });

        removeBtn.addEventListener('click', function () {
            userPolicies = userPolicies.filter(function (item) {
                return policyKey(item.UserId) !== policyKey(policy.UserId);
            });
            renderUserPolicies();
        });

        syncRowState(policy, modeSelect, delayInput);

        row.appendChild(nameCell);
        row.appendChild(modeSelect);
        row.appendChild(delayCell);
        row.appendChild(removeBtn);
        return row;
    }

    function renderAddUserOptions() {
        var configured = {};
        userPolicies.forEach(function (policy) {
            configured[policyKey(policy.UserId)] = true;
        });

        var available = users.filter(function (user) {
            return !configured[policyKey(user.Id)];
        });

        selectAddUser.innerHTML = '';
        if (!available.length) {
            var placeholder = document.createElement('option');
            placeholder.value = '';
            placeholder.textContent = users.length ? t('userPolicy.allConfigured') : t('userPolicy.noUsers');
            selectAddUser.appendChild(placeholder);
            selectAddUser.disabled = true;
            btnAddUserPolicy.disabled = true;
            return;
        }

        available.forEach(function (user) {
            var option = document.createElement('option');
            option.value = user.Id;
            option.textContent = user.Name;
            selectAddUser.appendChild(option);
        });

        selectAddUser.disabled = false;
        btnAddUserPolicy.disabled = false;
    }

    function renderStrmPathPrivacyUsers() {
        if (!strmPathPrivacyUsers || !strmPathPrivacyUsersEmpty) {
            return;
        }

        var selected = {};
        strmPathAllowedUserIds.forEach(function (id) {
            selected[policyKey(id)] = true;
        });

        var selectable = users.filter(function (user) {
            return !user.IsAdministrator;
        });

        strmPathPrivacyUsers.innerHTML = '';
        strmPathPrivacyUsersEmpty.style.display = selectable.length ? 'none' : 'block';

        selectable.forEach(function (user) {
            var label = document.createElement('label');
            label.className = 'fsrm-access-check';

            var checkbox = document.createElement('input');
            checkbox.type = 'checkbox';
            checkbox.value = policyKey(user.Id);
            checkbox.checked = selected[checkbox.value] === true;
            checkbox.addEventListener('change', function () {
                strmPathAllowedUserIds = collectStrmPathAllowedUserIds();
            });

            var name = document.createElement('span');
            name.textContent = user.Name;

            label.appendChild(checkbox);
            label.appendChild(name);
            strmPathPrivacyUsers.appendChild(label);
        });
    }

    function collectStrmPathAllowedUserIds() {
        var ids = [];
        if (!strmPathPrivacyUsers || !usersLoaded) {
            return strmPathAllowedUserIds.slice();
        }

        var inputs = strmPathPrivacyUsers.querySelectorAll('input[type="checkbox"]');
        for (var i = 0; i < inputs.length; i++) {
            if (inputs[i].checked) {
                ids.push(inputs[i].value);
            }
        }

        return normalizeStrmPathAllowedUserIds(ids);
    }

    function renderUserPolicies() {
        userPolicyRows.innerHTML = '';
        userPolicyEmpty.style.display = userPolicies.length ? 'none' : 'block';

        userPolicies.forEach(function (policy) {
            userPolicyRows.appendChild(createPolicyRow(policy));
        });

        renderAddUserOptions();
        updatePolicySummary();
    }

    function collectUserPolicies() {
        var result = [];
        userPolicies.forEach(function (policy) {
            if (!policy.Mode || policy.Mode === 'Inherit') {
                return;
            }

            result.push({
                UserId: policy.UserId,
                Mode: policy.Mode,
                BackgroundProbeDelaySeconds: policy.Mode === 'InstantBackgroundProbe'
                    && policy.BackgroundProbeDelaySeconds !== null
                    && policy.BackgroundProbeDelaySeconds !== undefined
                    ? clampDelaySeconds(policy.BackgroundProbeDelaySeconds)
                    : null
            });
        });
        return result;
    }

    function normalizePolicies(raw) {
        if (!raw || !raw.length) {
            return [];
        }

        var seen = {};
        var result = [];
        for (var i = 0; i < raw.length; i++) {
            var item = raw[i];
            if (!item || !item.UserId) {
                continue;
            }

            var key = policyKey(item.UserId);
            if (seen[key]) {
                continue;
            }
            seen[key] = true;

            result.push({
                UserId: item.UserId,
                Mode: policyModeLabels[item.Mode] ? item.Mode : 'Inherit',
                BackgroundProbeDelaySeconds: item.BackgroundProbeDelaySeconds === null
                    || item.BackgroundProbeDelaySeconds === undefined
                    ? null
                    : item.BackgroundProbeDelaySeconds
            });
        }
        return result;
    }

