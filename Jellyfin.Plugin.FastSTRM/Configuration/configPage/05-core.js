    function loadUsers() {
        return ApiClient.getUsers().then(function (list) {
            users = (list || []).map(function (user) {
                return {
                    Id: user.Id,
                    Name: user.Name || String(user.Id),
                    IsAdministrator: !!(user.Policy && user.Policy.IsAdministrator === true)
                };
            });
            usersLoaded = true;
            renderUserPolicies();
            renderStrmPathPrivacyUsers();
        }).catch(function () {
            lblUserPolicySummary.textContent = t('userPolicy.usersLoadFailed');
            btnAddUserPolicy.disabled = true;
            selectAddUser.disabled = true;
        });
    }

    function loadSummary(forceRefresh) {
        return apiGet('FastStrm/Summary' + (forceRefresh ? '?refresh=true' : '')).then(function (data) {
            lblTotal.textContent = data.Total;
            lblProbed.textContent = data.Probed;
            lblUnprobed.textContent = data.Unprobed;
            lblSizeMissing.textContent = data.SizeMissing === undefined || data.SizeMissing === null
                ? '-'
                : data.SizeMissing;

            if (!forceRefresh && data.Total === 0 && !summaryRetryTimer) {
                summaryRetryTimer = setTimeout(function () {
                    summaryRetryTimer = null;
                    loadSummary();
                }, 1500);
            }
        }).catch(function () {
        });
    }

    function loadStatus() {
        return apiGet('FastStrm/Probe/Status').then(function (data) {
            var stateText = STRINGS['status.state.' + data.State] ? t('status.state.' + data.State) : data.State;
            lblTaskState.textContent = stateText;
            lblCurrentItem.textContent = data.CurrentItem || '-';

            var pct = data.Total > 0 ? Math.round((data.Processed / data.Total) * 100) : 0;
            progressBar.style.width = pct + '%';

            if (data.State === 'Running' || data.State === 'Stopping' || data.State === 'Clearing') {
                btnStart.style.display = 'none';
                btnStop.style.display = 'inline-flex';
                btnClearStreamInfo.disabled = true;
                scheduleNextPoll();
            } else {
                btnStart.style.display = 'inline-flex';
                btnStop.style.display = 'none';
                btnClearStreamInfo.disabled = false;
                stopPolling();

                loadSummary(true);
                if (!summaryRetryTimer) {
                    summaryRetryTimer = setTimeout(function () {
                        summaryRetryTimer = null;
                        loadSummary();
                    }, 1200);
                }

                if (clearRequested) {
                    clearRequested = false;
                    alertDialog(t('clear.done'), t('clear.title'));
                }
            }
        });
    }

    function loadConfig() {
        return ApiClient.getPluginConfiguration(pluginId).then(function (config) {
            chkAutoProbe.checked = config.EnableAutoProbe;
            chkEnableIsoProbe.checked = config.EnableIsoProbe === true;
            txtIsoProbeTimeout.value = clampIsoProbeTimeout(config.IsoProbeTimeoutSeconds);
            txtIsoProbeMaxDownload.value = clampIsoProbeMaxDownload(config.IsoProbeMaxDownloadMegabytes);
            updateIsoProbeState();
            txtProbeConcurrency.value = clampConcurrency(config.MaxConcurrentProbes);
            txtRemoteSizeTimeout.value = clampRemoteSizeTimeout(config.RemoteSizeTimeoutSeconds);
            txtProbeIntervalMs.value = clampProbeIntervalMs(config.ProbeIntervalMs);
            txtProbeBatchSize.value = clampProbeBatchSize(config.ProbeBatchSize);
            txtProbeBatchPauseSeconds.value = clampProbeBatchPauseSeconds(config.ProbeBatchPauseSeconds);
            if (chkAllowPrivateNetworkTargets) {
                chkAllowPrivateNetworkTargets.checked = config.AllowPrivateNetworkTargets === true;
            }
            chkSkipProbeForUnprobed.checked = config.SkipProbeForUnprobedStrm !== false;
            selectUnprobedPlaybackMode.value = config.EnableBackgroundProbeForUnprobedStrm === true
                ? 'Background'
                : 'None';
            txtBackgroundProbeDelay.value = clampDelaySeconds(config.BackgroundProbeDelaySeconds);
            chkCancelProbeOnPlaybackStop.checked = config.CancelBackgroundProbeOnPlaybackStop !== false;
            updateUnprobedPlaybackState();

            chkEnableLiveTvDirectPlay.checked = config.EnableLiveTvDirectPlay === true;
            txtLiveTvDirectPlayClientBlacklist.value = config.LiveTvDirectPlayClientBlacklist || '';
            chkLiveTvDirectPlayIncludeManifest.checked = config.LiveTvDirectPlayIncludeManifest === true;
            chkLiveTvDirectPlayWebCompat.checked = config.LiveTvDirectPlayWebCompat !== false;
            updateLiveTvDirectPlayState();

            chkEnableStrmDirectRedirect.checked = config.EnableStrmDirectRedirect === true;
            txtStrmDirectRedirectClientBlacklist.value = config.StrmDirectRedirectClientBlacklist || '';
            chkStrmDirectRedirectFollow302.checked = config.StrmDirectRedirectFollow302 !== false;
            txtStrmDirectRedirectTimeout.value = clampStrmRedirectTimeout(config.StrmDirectRedirectTimeoutSeconds);
            txtStrmDirectRedirectLibraryPrefixes.value = config.StrmDirectRedirectLibraryPrefixes || '';
            txtStrmDirectRedirectUrlRewrites.value = config.StrmDirectRedirectUrlRewrites || '';
            chkStrmDirectRedirectIncludeAudio.checked = config.StrmDirectRedirectIncludeAudio !== false;
            chkStrmDirectRedirectIncludeManifest.checked = config.StrmDirectRedirectIncludeManifest === true;
            chkStrmDirectRedirectRequireRange.checked = config.StrmDirectRedirectRequireRange === true;
            chkStrmDirectRedirectPublishResolvedUrl.checked = config.StrmDirectRedirectPublishResolvedUrl === true;
            chkStrmDirectRedirectProxy.checked = config.StrmDirectRedirectProxy === true;
            chkStrmDirectRedirectRequireStatic.checked = config.StrmDirectRedirectRequireStatic === true;
            txtSubtitleStreamClientBlacklist.value = config.SubtitleStreamClientBlacklist || '';
            chkEnableAccessControl.checked = config.EnableAccessControl === true;
            accessRules = normalizeAccessRules(config.AccessControlRules);
            closeAccessRuleEditor();
            renderAccessRules();
            chkEnableStrmPathPrivacy.checked = config.EnableStrmPathPrivacy === true;
            strmPathAllowedUserIds = normalizeStrmPathAllowedUserIds(config.StrmPathAllowedUserIds);
            renderStrmPathPrivacyUsers();
            chkEnableIntroOutroFetch.checked = config.EnableIntroOutroFetch === true;
            chkIntroOutroSkipExistingSegments.checked = config.IntroOutroSkipExistingSegments !== false;
            chkIntroOutroAllowMissingRuntime.checked = config.IntroOutroAllowMissingRuntime === true;
            chkIntroOutroWebCard.checked = config.EnableWebIntroOutroCard === true;
            chkWebExternalPlayers.checked = config.EnableWebExternalPlayers !== false;
            chkWebSeriesProbe.checked = config.EnableWebSeriesProbe !== false;
            chkWebIconMetadataCss.checked = config.EnableWebIconMetadataCss === true;
            chkWebAbyssThemeCss.checked = config.EnableWebAbyssThemeCss === true;
            loadRatingsConfig(config);
            txtIntroOutroTheIntroDbApiKey.value = config.IntroOutroTheIntroDbApiKey || '';
            txtIntroOutroTheOtherDbApiKey.value = config.IntroOutroTheOtherDbApiKey || '';
            introOutroSelection = normalizeIntroOutroSelection(config.IntroOutroLibraries);
            if (introOutroLibrariesLoaded) {
                renderIntroOutroLibraries();
            }
            loadIntroOutroLibraries();
            updateStrmDirectRedirectState();

            globalDelaySeconds = clampDelaySeconds(config.BackgroundProbeDelaySeconds);
            userPolicies = normalizePolicies(config.UserPolicies);
            renderUserPolicies();
        });
    }

    function scheduleNextPoll() {
        if (!visible || pollTimer) {
            return;
        }
        pollTimer = setTimeout(pollStatus, 1500);
    }

    function pollStatus() {
        pollTimer = null;
        if (!visible) {
            return;
        }

        loadStatus().catch(function () {
            scheduleNextPoll();
        });
    }

    function stopPolling() {
        if (pollTimer) {
            clearTimeout(pollTimer);
            pollTimer = null;
        }
    }

    btnStart.addEventListener('click', function () {
        apiPost('FastStrm/Probe/Start?mode=' + encodeURIComponent(selectMode.value)).then(function () {
            loadStatus();
        }).catch(function () {
        });
    });

    btnStop.addEventListener('click', function () {
        clearRequested = false;
        apiPost('FastStrm/Probe/Stop').then(function () {
            loadStatus();
        }).catch(function () {
        });
    });

    btnClearStreamInfo.addEventListener('click', function () {
        confirmDanger(t('clear.warning'), t('clear.title')).then(function (confirmed) {
            if (!confirmed) {
                return;
            }

            clearRequested = true;
            btnClearStreamInfo.disabled = true;

            apiPost('FastStrm/StreamInfo/Clear').then(function () {
                loadStatus();
            }).catch(function () {
                clearRequested = false;
                btnClearStreamInfo.disabled = false;
                alertDialog(t('clear.failed'), t('clear.title'));
            });
        });
    });

    btnAddUserPolicy.addEventListener('click', function () {
        var userId = selectAddUser.value;
        if (!userId) {
            return;
        }

        var mode = selectAddMode.value;
        if (!validateNumberInput(txtAddDelay)) {
            focusInvalidField(txtAddDelay);
            return;
        }
        var delay = txtAddDelay.value.trim() === '' ? null : clampDelaySeconds(txtAddDelay.value);

        userPolicies = userPolicies.filter(function (policy) {
            return policyKey(policy.UserId) !== policyKey(userId);
        });
        userPolicies.push({
            UserId: userId,
            Mode: mode,
            BackgroundProbeDelaySeconds: mode === 'InstantBackgroundProbe' ? delay : null
        });

        txtAddDelay.value = '';
        clearFieldError(txtAddDelay);
        renderUserPolicies();
    });

    function updateAddRowState() {
        var background = selectAddMode.value === 'InstantBackgroundProbe';
        txtAddDelay.disabled = !background;
        txtAddDelay.style.opacity = background ? '1' : '0.45';
        txtAddDelay.placeholder = t('userPolicy.inheritGlobal', globalDelaySeconds);
        if (!background) {
            txtAddDelay.value = '';
            clearFieldError(txtAddDelay);
        }
    }

    selectAddMode.addEventListener('change', updateAddRowState);

    form.addEventListener('submit', function (e) {
        e.preventDefault();

        var firstInvalid = validateForm();
        if (firstInvalid) {
            setSaveStatus(t('save.invalid'), 'error');
            focusInvalidField(firstInvalid);
            return;
        }

        if (!accessRuleEditor.hidden && !commitAccessRuleEditor()) {
            setSaveStatus(t('save.invalid'), 'error');
            activateTab('clients');
            return;
        }

        var accessError = validateAccessRulesForSave();
        if (accessError) {
            setSaveStatus(accessError, 'error');
            activateTab('clients');
            return;
        }

        var accessMessage = accessControlConfirmationMessage();
        if (accessMessage) {
            confirmDanger(accessMessage, t('accessControl.confirmTitle')).then(function (confirmed) {
                if (confirmed) {
                    saveConfiguration();
                }
            });
            return;
        }

        saveConfiguration();
    });

    function saveConfiguration() {
        setSaveStatus('');
        ApiClient.getPluginConfiguration(pluginId).then(function (config) {
            config.EnableAutoProbe = chkAutoProbe.checked;
            config.EnableIsoProbe = chkEnableIsoProbe.checked;
            config.IsoProbeTimeoutSeconds = clampIsoProbeTimeout(txtIsoProbeTimeout.value);
            config.IsoProbeMaxDownloadMegabytes = clampIsoProbeMaxDownload(txtIsoProbeMaxDownload.value);
            config.SkipProbeForUnprobedStrm = chkSkipProbeForUnprobed.checked;
            config.EnableBackgroundProbeForUnprobedStrm = selectUnprobedPlaybackMode.value === 'Background';
            config.BackgroundProbeDelaySeconds = clampDelaySeconds(txtBackgroundProbeDelay.value);
            config.CancelBackgroundProbeOnPlaybackStop = chkCancelProbeOnPlaybackStop.checked;
            config.MaxConcurrentProbes = clampConcurrency(txtProbeConcurrency.value);
            config.RemoteSizeTimeoutSeconds = clampRemoteSizeTimeout(txtRemoteSizeTimeout.value);
            config.ProbeIntervalMs = clampProbeIntervalMs(txtProbeIntervalMs.value);
            config.ProbeBatchSize = clampProbeBatchSize(txtProbeBatchSize.value);
            config.ProbeBatchPauseSeconds = clampProbeBatchPauseSeconds(txtProbeBatchPauseSeconds.value);
            if (chkAllowPrivateNetworkTargets) {
                config.AllowPrivateNetworkTargets = chkAllowPrivateNetworkTargets.checked;
            }
            config.EnableLiveTvDirectPlay = chkEnableLiveTvDirectPlay.checked;
            config.LiveTvDirectPlayClientBlacklist = txtLiveTvDirectPlayClientBlacklist.value.trim();
            config.LiveTvDirectPlayIncludeManifest = chkLiveTvDirectPlayIncludeManifest.checked;
            config.LiveTvDirectPlayWebCompat = chkLiveTvDirectPlayWebCompat.checked;
            config.EnableStrmDirectRedirect = chkEnableStrmDirectRedirect.checked;
            config.StrmDirectRedirectClientBlacklist = txtStrmDirectRedirectClientBlacklist.value.trim();
            config.StrmDirectRedirectFollow302 = chkStrmDirectRedirectFollow302.checked;
            config.StrmDirectRedirectTimeoutSeconds = clampStrmRedirectTimeout(txtStrmDirectRedirectTimeout.value);
            config.StrmDirectRedirectLibraryPrefixes = txtStrmDirectRedirectLibraryPrefixes.value;
            config.StrmDirectRedirectUrlRewrites = txtStrmDirectRedirectUrlRewrites.value;
            config.StrmDirectRedirectIncludeAudio = chkStrmDirectRedirectIncludeAudio.checked;
            config.StrmDirectRedirectIncludeManifest = chkStrmDirectRedirectIncludeManifest.checked;
            config.StrmDirectRedirectRequireRange = chkStrmDirectRedirectRequireRange.checked;
            config.StrmDirectRedirectPublishResolvedUrl = chkStrmDirectRedirectPublishResolvedUrl.checked;
            config.StrmDirectRedirectProxy = chkStrmDirectRedirectProxy.checked;
            config.StrmDirectRedirectRequireStatic = chkStrmDirectRedirectRequireStatic.checked;
            config.SubtitleStreamClientBlacklist = txtSubtitleStreamClientBlacklist.value;
            config.EnableAccessControl = chkEnableAccessControl.checked;
            config.AccessControlRules = collectAccessRules();
            config.EnableStrmPathPrivacy = chkEnableStrmPathPrivacy.checked;
            config.StrmPathAllowedUserIds = collectStrmPathAllowedUserIds();
            config.EnableIntroOutroFetch = chkEnableIntroOutroFetch.checked;
            config.IntroOutroSkipExistingSegments = chkIntroOutroSkipExistingSegments.checked;
            config.IntroOutroAllowMissingRuntime = chkIntroOutroAllowMissingRuntime.checked;
            config.EnableWebIntroOutroCard = chkIntroOutroWebCard.checked;
            config.EnableWebExternalPlayers = chkWebExternalPlayers.checked;
            config.EnableWebSeriesProbe = chkWebSeriesProbe.checked;
            config.EnableWebIconMetadataCss = chkWebIconMetadataCss.checked;
            config.EnableWebAbyssThemeCss = chkWebAbyssThemeCss.checked;
            config.Ratings = collectRatingsConfig(config);
            config.IntroOutroTheIntroDbApiKey = txtIntroOutroTheIntroDbApiKey.value.trim();
            config.IntroOutroTheOtherDbApiKey = txtIntroOutroTheOtherDbApiKey.value.trim();
            if (introOutroLibrariesLoaded) {
                config.IntroOutroLibraries = collectIntroOutroLibraries();
            }
            config.UserPolicies = collectUserPolicies();
            txtBackgroundProbeDelay.value = config.BackgroundProbeDelaySeconds;
            txtProbeConcurrency.value = config.MaxConcurrentProbes;
            txtRemoteSizeTimeout.value = config.RemoteSizeTimeoutSeconds;
            txtIsoProbeTimeout.value = config.IsoProbeTimeoutSeconds;
            txtIsoProbeMaxDownload.value = config.IsoProbeMaxDownloadMegabytes;
            txtProbeIntervalMs.value = config.ProbeIntervalMs;
            txtProbeBatchSize.value = config.ProbeBatchSize;
            txtProbeBatchPauseSeconds.value = config.ProbeBatchPauseSeconds;
            txtStrmDirectRedirectTimeout.value = config.StrmDirectRedirectTimeoutSeconds;
            return ApiClient.updatePluginConfiguration(pluginId, config).then(function () {
                Dashboard.processPluginConfigurationUpdateResult();

                globalDelaySeconds = config.BackgroundProbeDelaySeconds;
                userPolicies = normalizePolicies(config.UserPolicies);
                renderUserPolicies();
                accessRules = normalizeAccessRules(config.AccessControlRules);
                closeAccessRuleEditor();
                renderAccessRules();
                strmPathAllowedUserIds = normalizeStrmPathAllowedUserIds(config.StrmPathAllowedUserIds);
                renderStrmPathPrivacyUsers();
                updateAddRowState();
                setSaveStatus(t('save.saved'), 'success');
            });
        }).catch(function () {
            setSaveStatus(t('save.failed'), 'error');
        });
    }

    form.addEventListener('blur', function (e) {
        var target = e.target;
        if (!target || !target.matches) {
            return;
        }
        if (target.matches('input[type="number"]')) {
            validateNumberInput(target);
        } else if (target === txtStrmDirectRedirectUrlRewrites) {
            validateRewritesInput();
        }
    }, true);

    form.addEventListener('input', function (e) {
        var target = e.target;
        if (!target || !target.matches) {
            return;
        }
        if (target === txtStrmDirectRedirectUrlRewrites || target.matches('input[type="number"]')) {
            clearFieldError(target);
        }
    });

    chkSkipProbeForUnprobed.addEventListener('change', updateUnprobedPlaybackState);
    selectUnprobedPlaybackMode.addEventListener('change', updateUnprobedPlaybackState);
    chkEnableLiveTvDirectPlay.addEventListener('change', updateLiveTvDirectPlayState);
    chkEnableIsoProbe.addEventListener('change', updateIsoProbeState);
    chkEnableStrmDirectRedirect.addEventListener('change', updateStrmDirectRedirectState);
    chkStrmDirectRedirectFollow302.addEventListener('change', updateStrmDirectRedirectState);

    for (var tabIndex = 0; tabIndex < tabButtons.length; tabIndex++) {
        (function (index) {
            var tabButton = tabButtons[index];
            tabButton.addEventListener('click', function () {
                activateTab(tabButton.getAttribute('data-tab'));
            });
            tabButton.addEventListener('keydown', function (e) {
                if (e.key === 'ArrowRight' || e.key === 'ArrowLeft') {
                    e.preventDefault();
                    var step = e.key === 'ArrowRight' ? 1 : -1;
                    var next = (index + step + tabButtons.length) % tabButtons.length;
                    activateTab(tabButtons[next].getAttribute('data-tab'), true);
                } else if (e.key === 'Home') {
                    e.preventDefault();
                    activateTab(tabButtons[0].getAttribute('data-tab'), true);
                } else if (e.key === 'End') {
                    e.preventDefault();
                    activateTab(tabButtons[tabButtons.length - 1].getAttribute('data-tab'), true);
                }
            });
        })(tabIndex);
    }

    activateTab(currentTab);

    view.addEventListener('viewshow', function () {
        applyAbyssTheme();
        visible = true;
        activateTab(currentTab);
        applyTranslations();
        loadSummary();
        loadStatus().catch(function () {
        });
        loadIntroOutroCleanupStatus();
        updateRatingsHealthLink();
        loadConfig().then(loadUsers).catch(function () {
            setSaveStatus(t('load.failed'), 'error');
        });
        updateUnprobedPlaybackState();
        updateAddRowState();
        updateLiveTvDirectPlayState();
        updateStrmDirectRedirectState();
        updateIsoProbeState();
    });

    view.addEventListener('viewhide', function () {
        visible = false;
        stopPolling();
        stopIntroOutroCleanupPolling();

        if (summaryRetryTimer) {
            clearTimeout(summaryRetryTimer);
            summaryRetryTimer = null;
        }
    });
