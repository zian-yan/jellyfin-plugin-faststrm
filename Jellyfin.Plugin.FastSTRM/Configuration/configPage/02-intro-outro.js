    function apiGet(path) {
        return ApiClient.ajax({ url: ApiClient.getUrl(path), type: 'GET', dataType: 'json' });
    }

    function apiPost(path) {
        return ApiClient.ajax({ url: ApiClient.getUrl(path), type: 'POST' });
    }

    function confirmDanger(message, title) {
        var dashboard = window.Dashboard;

        if (dashboard && typeof dashboard.confirm === 'function') {
            return new Promise(function (resolve) {
                var settled = false;
                var done = function (result) {
                    if (settled) {
                        return;
                    }
                    settled = true;
                    resolve(result === true);
                };

                try {
                    var result = dashboard.confirm(message, title, done);
                    if (result && typeof result.then === 'function') {
                        result.then(done, function () {
                            done(false);
                        });
                    } else if (typeof result === 'boolean') {
                        done(result);
                    }
                } catch (e) {
                    done(window.confirm(title + '\n\n' + message));
                }
            });
        }

        return Promise.resolve(window.confirm(title + '\n\n' + message));
    }

    function alertDialog(message, title) {
        if (window.Dashboard && typeof window.Dashboard.alert === 'function') {
            window.Dashboard.alert(message, title);
            return;
        }
        window.alert(message);
    }

    function normalizeIntroOutroSelection(items) {
        var selection = {};
        if (!Array.isArray(items)) {
            return selection;
        }

        for (var i = 0; i < items.length; i++) {
            var item = items[i];
            if (!item) {
                continue;
            }

            var id = String(item.LibraryId || item.libraryId || '').toLowerCase();
            if (!id) {
                continue;
            }

            var useTheIntroDb = item.UseTheIntroDb === true || item.useTheIntroDb === true;
            var useTheOtherDb = item.UseTheOtherDb === true || item.useTheOtherDb === true;
            var useIntroDb = item.UseIntroDb === true || item.useIntroDb === true;
            if (!useTheIntroDb && !useTheOtherDb && !useIntroDb) {
                continue;
            }

            var current = selection[id] || { useTheIntroDb: false, useTheOtherDb: false, useIntroDb: false };
            current.useTheIntroDb = current.useTheIntroDb || useTheIntroDb;
            current.useTheOtherDb = current.useTheOtherDb || useTheOtherDb;
            current.useIntroDb = current.useIntroDb || useIntroDb;
            selection[id] = current;
        }

        return selection;
    }

    function collectIntroOutroLibraries() {
        var result = [];
        for (var i = 0; i < introOutroLibraries.length; i++) {
            var library = introOutroLibraries[i];
            var selected = introOutroSelection[library.id] || {};
            var useTheIntroDb = selected.useTheIntroDb === true;
            var useTheOtherDb = selected.useTheOtherDb === true;
            var useIntroDb = selected.useIntroDb === true;
            if (!useTheIntroDb && !useTheOtherDb && !useIntroDb) {
                continue;
            }

            result.push({
                LibraryId: library.id,
                UseTheIntroDb: useTheIntroDb,
                UseTheOtherDb: useTheOtherDb,
                UseIntroDb: useIntroDb
            });
        }

        return result;
    }

    function renderIntroOutroLibraries() {
        while (introOutroLibraryRows.firstChild) {
            introOutroLibraryRows.removeChild(introOutroLibraryRows.firstChild);
        }

        var hasLibraries = introOutroLibraries.length > 0;
        introOutroLibraryEmpty.hidden = hasLibraries;
        introOutroLibraryRows.hidden = !hasLibraries;

        for (var i = 0; i < introOutroLibraries.length; i++) {
            (function (library) {
                var row = document.createElement('div');
                row.className = 'fsrm-intro-lib';

                var name = document.createElement('div');
                name.className = 'fsrm-intro-lib-name';
                name.textContent = library.name;
                name.title = library.name;
                row.appendChild(name);

                var selected = introOutroSelection[library.id] || {};

                var introLabel = document.createElement('label');
                introLabel.className = 'fsrm-intro-source';
                var introCheck = document.createElement('input');
                introCheck.type = 'checkbox';
                introCheck.checked = selected.useTheIntroDb === true;
                introLabel.appendChild(introCheck);
                var introText = document.createElement('span');
                introText.textContent = 'TheIntroDB';
                introLabel.appendChild(introText);
                row.appendChild(introLabel);

                var otherLabel = document.createElement('label');
                otherLabel.className = 'fsrm-intro-source';
                var otherCheck = document.createElement('input');
                otherCheck.type = 'checkbox';
                otherCheck.checked = selected.useTheOtherDb === true;
                otherLabel.appendChild(otherCheck);
                var otherText = document.createElement('span');
                otherText.textContent = 'TheOtherDB';
                otherLabel.appendChild(otherText);
                row.appendChild(otherLabel);

                var introDbLabel = document.createElement('label');
                introDbLabel.className = 'fsrm-intro-source';
                var introDbCheck = document.createElement('input');
                introDbCheck.type = 'checkbox';
                introDbCheck.checked = selected.useIntroDb === true;
                introDbLabel.appendChild(introDbCheck);
                var introDbText = document.createElement('span');
                introDbText.textContent = 'IntroDB';
                introDbLabel.appendChild(introDbText);
                row.appendChild(introDbLabel);

                var updateSelection = function () {
                    var current = introOutroSelection[library.id] || {};
                    current.useTheIntroDb = introCheck.checked;
                    current.useTheOtherDb = otherCheck.checked;
                    current.useIntroDb = introDbCheck.checked;
                    introOutroSelection[library.id] = current;
                };
                introCheck.addEventListener('change', updateSelection);
                otherCheck.addEventListener('change', updateSelection);
                introDbCheck.addEventListener('change', updateSelection);

                var clearButton = document.createElement('button');
                clearButton.type = 'button';
                clearButton.setAttribute('is', 'emby-button');
                clearButton.className = 'raised emby-button fsrm-intro-clear';
                clearButton.textContent = t('introOutro.clear');
                clearButton.disabled = introOutroCleanupBusy;
                clearButton.addEventListener('click', function () {
                    requestIntroOutroCleanup(library);
                });
                row.appendChild(clearButton);

                introOutroLibraryRows.appendChild(row);
            })(introOutroLibraries[i]);
        }
    }

    function loadIntroOutroLibraries() {
        return apiGet('FastStrm/IntroOutro/Libraries').then(function (items) {
            introOutroLibraries = [];
            if (Array.isArray(items)) {
                for (var i = 0; i < items.length; i++) {
                    var item = items[i];
                    if (!item || !item.Id) {
                        continue;
                    }

                    var id = String(item.Id).toLowerCase();
                    introOutroLibraries.push({
                        id: id,
                        name: String(item.Name || item.Id)
                    });
                }
            }

            introOutroLibrariesLoaded = true;
            introOutroLibraryEmpty.textContent = t('introOutro.noLibraries');
            renderIntroOutroLibraries();
        }).catch(function () {
            introOutroLibrariesLoaded = false;
            introOutroLibraries = [];
            while (introOutroLibraryRows.firstChild) {
                introOutroLibraryRows.removeChild(introOutroLibraryRows.firstChild);
            }
            introOutroLibraryEmpty.hidden = false;
            introOutroLibraryEmpty.textContent = t('introOutro.loadFailed');
        });
    }

    function setIntroOutroClearButtonsDisabled(disabled) {
        var buttons = introOutroLibraryRows.querySelectorAll('.fsrm-intro-clear');
        for (var i = 0; i < buttons.length; i++) {
            buttons[i].disabled = disabled;
        }
    }

    function stopIntroOutroCleanupPolling() {
        introOutroCleanupPolling = false;
        if (introOutroCleanupTimer) {
            clearTimeout(introOutroCleanupTimer);
            introOutroCleanupTimer = null;
        }
    }

    function scheduleIntroOutroCleanupPolling(delay) {
        if (!visible) {
            return;
        }
        if (introOutroCleanupTimer) {
            clearTimeout(introOutroCleanupTimer);
        }
        introOutroCleanupPolling = true;
        introOutroCleanupTimer = setTimeout(function () {
            introOutroCleanupTimer = null;
            loadIntroOutroCleanupStatus();
        }, delay || 1000);
    }

    function updateIntroOutroCleanupUi(snapshot) {
        if (!snapshot) {
            return;
        }

        var state = snapshot.State || 'Idle';
        introOutroCleanupBusy = state === 'Running';
        setIntroOutroClearButtonsDisabled(introOutroCleanupBusy);

        var libraryName = snapshot.LibraryName || '';
        var text = '';
        var isError = false;
        if (state === 'Running') {
            text = t(
                'introOutro.statusRunning',
                libraryName,
                snapshot.Processed || 0,
                snapshot.Total || 0);
        } else if (state === 'Completed') {
            text = t(
                'introOutro.statusCompleted',
                snapshot.Processed || 0,
                snapshot.Total || 0,
                snapshot.ItemsCleared || 0,
                snapshot.SegmentsCleared || 0,
                snapshot.Failed || 0);
        } else if (state === 'Cancelled') {
            text = t(
                'introOutro.statusCancelled',
                snapshot.Processed || 0,
                snapshot.Total || 0,
                snapshot.ItemsCleared || 0,
                snapshot.SegmentsCleared || 0);
        } else if (state === 'Failed') {
            text = t('introOutro.statusFailed');
            isError = true;
        }

        lblIntroOutroCleanupStatus.textContent = text;
        lblIntroOutroCleanupStatus.classList.toggle('is-error', isError);

        if (state === 'Running') {
            scheduleIntroOutroCleanupPolling(1000);
        } else {
            stopIntroOutroCleanupPolling();
        }
    }

    function loadIntroOutroCleanupStatus() {
        return apiGet('FastStrm/IntroOutro/Clear/Status').then(function (snapshot) {
            updateIntroOutroCleanupUi(snapshot);
        }).catch(function () {
            if (introOutroCleanupBusy) {
                scheduleIntroOutroCleanupPolling(2000);
            } else if (!introOutroCleanupTimer) {
                lblIntroOutroCleanupStatus.textContent = t('introOutro.statusLoadFailed');
                lblIntroOutroCleanupStatus.classList.add('is-error');
            }
        });
    }

    function requestIntroOutroCleanup(library) {
        if (introOutroCleanupBusy) {
            return;
        }

        confirmDanger(
            t('introOutro.clearConfirm', library.name),
            t('introOutro.clearTitle')).then(function (confirmed) {
            if (!confirmed) {
                return;
            }

            introOutroCleanupBusy = true;
            setIntroOutroClearButtonsDisabled(true);
            stopIntroOutroCleanupPolling();
            lblIntroOutroCleanupStatus.classList.remove('is-error');
            lblIntroOutroCleanupStatus.textContent = t('introOutro.clearStarting');

            apiPost('FastStrm/IntroOutro/Clear?libraryId=' + encodeURIComponent(library.id))
                .then(function () {
                    return loadIntroOutroCleanupStatus();
                })
                .catch(function () {
                    introOutroCleanupBusy = false;
                    setIntroOutroClearButtonsDisabled(false);
                    lblIntroOutroCleanupStatus.classList.add('is-error');
                    lblIntroOutroCleanupStatus.textContent = t('introOutro.clearStartFailed');
                });
        });
    }

    function clampDelaySeconds(value) {
