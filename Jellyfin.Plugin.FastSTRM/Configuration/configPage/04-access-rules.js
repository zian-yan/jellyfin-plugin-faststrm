    function newAccessRuleId() {
        if (window.crypto && typeof window.crypto.randomUUID === 'function') {
            return window.crypto.randomUUID();
        }

        return 'xxxxxxxx-xxxx-4xxx-yxxx-xxxxxxxxxxxx'.replace(/[xy]/g, function (c) {
            var r = Math.random() * 16 | 0;
            var v = c === 'x' ? r : (r & 0x3 | 0x8);
            return v.toString(16);
        });
    }

    function normalizeRuleLines(value) {
        var list = value;
        if (typeof list === 'string') {
            list = list.split(/\r?\n/);
        }
        if (!Array.isArray(list)) {
            return [];
        }

        var result = [];
        list.forEach(function (item) {
            if (item === null || item === undefined) {
                return;
            }
            var text = String(item).trim();
            if (text) {
                result.push(text);
            }
        });
        return result;
    }

    function normalizeAccessRules(raw) {
        if (!Array.isArray(raw)) {
            return [];
        }

        var seen = {};
        var result = [];
        raw.forEach(function (item) {
            if (!item) {
                return;
            }

            var id = String(item.Id || '').toLowerCase();
            if (!id || seen[id]) {
                id = newAccessRuleId();
            }
            seen[id] = true;

            result.push({
                Id: id,
                Name: typeof item.Name === 'string' ? item.Name.trim() : '',
                Enabled: item.Enabled !== false,
                Domains: normalizeRuleLines(item.Domains),
                Clients: normalizeRuleLines(item.Clients)
            });
        });
        return result;
    }

    function normalizeAccessDomain(value) {
        var text = String(value || '').trim();
        if (text.charAt(text.length - 1) === '.') {
            text = text.slice(0, -1);
        }
        if (!text || text.length > 253) {
            return null;
        }
        if (/[\u0000-\u0020\u007F-\u009F\/\\:*?#@\[\]\u2028\u2029]/.test(text)) {
            return null;
        }

        var ascii;
        try {
            ascii = new URL('http://' + text + '/').hostname.toLowerCase();
        } catch (e) {
            return null;
        }

        if (!ascii || ascii.length > 253 || ascii.indexOf('[') >= 0 || ascii.indexOf(':') >= 0) {
            return null;
        }
        if (/^\d{1,3}(\.\d{1,3}){3}$/.test(ascii)) {
            return null;
        }
        if (ascii.indexOf('.') < 0 && /^\d+$/.test(ascii)) {
            return null;
        }

        var labels = ascii.split('.');
        for (var i = 0; i < labels.length; i++) {
            var label = labels[i];
            if (!label || label.length > 63) {
                return null;
            }
            if (label.charAt(0) === '-' || label.charAt(label.length - 1) === '-') {
                return null;
            }
            if (!/^[a-z0-9-]+$/.test(label)) {
                return null;
            }
        }
        return ascii;
    }

    function normalizeAccessClient(value) {
        var text = String(value || '').trim();
        if (text.length < 2 || text.length > 128) {
            return null;
        }
        if (/[\u0000-\u001F\u007F-\u009F\u2028\u2029]/.test(text)) {
            return null;
        }
        return text;
    }

    function parseRuleList(value, normalizer) {
        var lines = normalizeRuleLines(value);
        var seen = {};
        var items = [];
        var invalid = [];
        lines.forEach(function (line) {
            var normalized = normalizer(line);
            if (!normalized) {
                invalid.push(line);
                return;
            }
            var key = normalized.toLowerCase();
            if (seen[key]) {
                return;
            }
            seen[key] = true;
            items.push(normalized);
        });
        return { Items: items, Invalid: invalid };
    }

    function validateAccessRuleDraft(name, domainsRaw, clientsRaw) {
        var ruleName = typeof name === 'string' ? name.trim() : '';
        if (ruleName.length > 64) {
            return { ok: false, message: t('accessControl.nameTooLong') };
        }

        var domains = parseRuleList(domainsRaw, normalizeAccessDomain);
        if (domains.Invalid.length) {
            return { ok: false, message: t('accessControl.invalidDomain', domains.Invalid[0]) };
        }

        var clients = parseRuleList(clientsRaw, normalizeAccessClient);
        if (clients.Invalid.length) {
            return { ok: false, message: t('accessControl.invalidClient', clients.Invalid[0]) };
        }

        if (!domains.Items.length || !clients.Items.length) {
            return { ok: false, message: t('accessControl.invalidEmpty') };
        }
        if (domains.Items.length > 50) {
            return { ok: false, message: t('accessControl.tooManyDomains') };
        }
        if (clients.Items.length > 50) {
            return { ok: false, message: t('accessControl.tooManyClients') };
        }

        return {
            ok: true,
            name: ruleName,
            domains: domains.Items,
            clients: clients.Items
        };
    }

    function findAccessRuleIndex(id) {
        for (var i = 0; i < accessRules.length; i++) {
            if (String(accessRules[i].Id).toLowerCase() === String(id).toLowerCase()) {
                return i;
            }
        }
        return -1;
    }

    function openAccessRuleEditor(rule) {
        accessRuleEditingId = rule ? rule.Id : null;
        lblAccessRuleEditorTitle.textContent = t(rule ? 'accessControl.editorEdit' : 'accessControl.editorAdd');
        txtAccessRuleName.value = rule ? (rule.Name || '') : '';
        chkAccessRuleEnabled.checked = rule ? rule.Enabled !== false : true;
        txtAccessRuleDomains.value = rule ? rule.Domains.join('\n') : '';
        txtAccessRuleClients.value = rule ? rule.Clients.join('\n') : '';
        lblAccessRuleError.textContent = '';
        accessRuleEditor.hidden = false;

        try {
            txtAccessRuleDomains.focus({ preventScroll: true });
        } catch (e) {
            txtAccessRuleDomains.focus();
        }
    }

    function closeAccessRuleEditor() {
        accessRuleEditingId = null;
        accessRuleEditor.hidden = true;
        lblAccessRuleError.textContent = '';
    }

    function createAccessRuleRow(rule) {
        var row = document.createElement('div');
        row.className = 'fsrm-access-rule';

        var main = document.createElement('div');
        main.className = 'fsrm-access-rule-main';

        var nameLine = document.createElement('div');
        nameLine.className = 'fsrm-access-rule-name';

        var name = document.createElement('span');
        name.textContent = rule.Name || t('accessControl.nameFallback');
        nameLine.appendChild(name);

        var badge = document.createElement('span');
        badge.className = 'fsrm-access-badge';
        badge.textContent = t(rule.Enabled ? 'accessControl.statusEnabled' : 'accessControl.statusDisabled');
        nameLine.appendChild(badge);
        main.appendChild(nameLine);

        var domains = document.createElement('div');
        domains.className = 'fsrm-access-rule-meta';
        domains.textContent = t('accessControl.domainsSummary') + (rule.Domains.join(', ') || '-');
        main.appendChild(domains);

        var clients = document.createElement('div');
        clients.className = 'fsrm-access-rule-meta';
        clients.textContent = t('accessControl.clientsSummary') + (rule.Clients.join(', ') || '-');
        main.appendChild(clients);

        var actions = document.createElement('div');
        actions.className = 'fsrm-access-rule-actions';

        var edit = document.createElement('button');
        edit.type = 'button';
        edit.className = 'raised fsrm-row-remove';
        edit.textContent = t('accessControl.edit');
        edit.addEventListener('click', function () {
            openAccessRuleEditor(rule);
        });
        actions.appendChild(edit);

        var remove = document.createElement('button');
        remove.type = 'button';
        remove.className = 'raised fsrm-row-remove';
        remove.textContent = t('accessControl.delete');
        remove.addEventListener('click', function () {
            accessRules = accessRules.filter(function (item) {
                return item.Id !== rule.Id;
            });
            if (accessRuleEditingId === rule.Id) {
                closeAccessRuleEditor();
            }
            renderAccessRules();
        });
        actions.appendChild(remove);

        row.appendChild(main);
        row.appendChild(actions);
        return row;
    }

    function renderAccessRules() {
        accessRuleRows.innerHTML = '';
        accessRuleEmpty.style.display = accessRules.length ? 'none' : 'block';
        accessRules.forEach(function (rule) {
            accessRuleRows.appendChild(createAccessRuleRow(rule));
        });
    }

    function commitAccessRuleEditor() {
        if (accessRuleEditor.hidden) {
            return true;
        }

        if (!accessRuleEditingId && accessRules.length >= 100) {
            lblAccessRuleError.textContent = t('accessControl.tooManyRules');
            return false;
        }

        var result = validateAccessRuleDraft(
            txtAccessRuleName.value,
            txtAccessRuleDomains.value,
            txtAccessRuleClients.value);
        if (!result.ok) {
            lblAccessRuleError.textContent = result.message;
            return false;
        }

        var normalized = {
            Id: accessRuleEditingId || newAccessRuleId(),
            Name: result.name,
            Enabled: chkAccessRuleEnabled.checked,
            Domains: result.domains,
            Clients: result.clients
        };

        var index = accessRuleEditingId ? findAccessRuleIndex(accessRuleEditingId) : -1;
        if (index >= 0) {
            accessRules[index] = normalized;
        } else {
            accessRules.push(normalized);
        }

        renderAccessRules();
        closeAccessRuleEditor();
        return true;
    }

    function collectAccessRules() {
        return accessRules.map(function (rule) {
            return {
                Id: rule.Id,
                Name: (rule.Name || '').trim(),
                Enabled: rule.Enabled !== false,
                Domains: rule.Domains.slice(),
                Clients: rule.Clients.slice()
            };
        });
    }

    function validateAccessRulesForSave() {
        if (accessRules.length > 100) {
            return t('accessControl.tooManyRules');
        }

        for (var i = 0; i < accessRules.length; i++) {
            var rule = accessRules[i];
            var result = validateAccessRuleDraft(rule.Name, rule.Domains, rule.Clients);
            if (!result.ok) {
                return result.message;
            }
            rule.Name = result.name;
            rule.Domains = result.domains;
            rule.Clients = result.clients;
        }

        if (chkEnableAccessControl.checked && accessRules.length === 0) {
            return t('accessControl.enableNeedsRule');
        }

        return '';
    }

    function accessControlConfirmationMessage() {
        if (!chkEnableAccessControl.checked || accessRules.length === 0) {
            return '';
        }

        var currentHost = normalizeAccessDomain(window.location.hostname) || '';
        var selfHost = currentHost && accessRules.some(function (rule) {
            return rule.Enabled !== false && rule.Domains.some(function (domain) {
                return normalizeAccessDomain(domain) === currentHost;
            });
        });

        return selfHost
            ? t('accessControl.confirmSelfHost', window.location.hostname)
            : t('accessControl.confirmSave');
    }

    btnAddAccessRule.addEventListener('click', function () {
        if (accessRules.length >= 100) {
            setSaveStatus(t('accessControl.tooManyRules'), 'error');
            return;
        }
        openAccessRuleEditor(null);
    });

    btnSaveAccessRule.addEventListener('click', function () {
        commitAccessRuleEditor();
    });

    btnCancelAccessRule.addEventListener('click', function () {
        closeAccessRuleEditor();
    });

