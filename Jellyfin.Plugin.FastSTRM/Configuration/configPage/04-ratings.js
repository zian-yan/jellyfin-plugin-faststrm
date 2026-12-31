    var txtRatingsMdbListApiKey = view.querySelector('#txtRatingsMdbListApiKey');
    var txtRatingsTmdbApiKey = view.querySelector('#txtRatingsTmdbApiKey');
    var txtRatingsKinopoiskApiKey = view.querySelector('#txtRatingsKinopoiskApiKey');
    var chkRatingsEnableMdbList = view.querySelector('#chkRatingsEnableMdbList');
    var chkRatingsEnableTmdb = view.querySelector('#chkRatingsEnableTmdb');
    var chkRatingsEnableAniList = view.querySelector('#chkRatingsEnableAniList');
    var chkRatingsEnableKinopoisk = view.querySelector('#chkRatingsEnableKinopoisk');
    var chkRatingsEnableDouban = view.querySelector('#chkRatingsEnableDouban');
    var chkRatingsEnableAllocine = view.querySelector('#chkRatingsEnableAllocine');
    var chkRatingsEnableCertifications = view.querySelector('#chkRatingsEnableCertifications');
    var chkRatingsEnableEpisodeRatings = view.querySelector('#chkRatingsEnableEpisodeRatings');
    var chkRatingsEnableWebInjection = view.querySelector('#chkRatingsEnableWebInjection');
    var chkWebRatingsInjection = view.querySelector('#chkWebRatingsInjection');
    var chkRatingsHideBuiltIn = view.querySelector('#chkRatingsHideBuiltIn');
    var chkRatingsShowTooltip = view.querySelector('#chkRatingsShowTooltip');
    var txtRatingsMaxPerItem = view.querySelector('#txtRatingsMaxPerItem');
    var txtRatingsCacheMinutes = view.querySelector('#txtRatingsCacheMinutes');
    var txtRatingsCacheRetentionDays = view.querySelector('#txtRatingsCacheRetentionDays');
    var txtRatingsMaxCacheEntries = view.querySelector('#txtRatingsMaxCacheEntries');
    var txtRatingsPrewarmMaxItems = view.querySelector('#txtRatingsPrewarmMaxItems');
    var txtRatingsPrewarmConcurrency = view.querySelector('#txtRatingsPrewarmConcurrency');
    var txtRatingsTimeoutSeconds = view.querySelector('#txtRatingsTimeoutSeconds');
    var txtRatingsEnrichmentGraceMs = view.querySelector('#txtRatingsEnrichmentGraceMs');
    var txtRatingsHttpProxy = view.querySelector('#txtRatingsHttpProxy');
    var txtRatingsFailureThreshold = view.querySelector('#txtRatingsFailureThreshold');
    var txtRatingsCooldownMinutes = view.querySelector('#txtRatingsCooldownMinutes');
    var txtRatingsRateLimitPerMinute = view.querySelector('#txtRatingsRateLimitPerMinute');
    var chkRatingsRequireAuth = view.querySelector('#chkRatingsRequireAuth');
    var chkRatingsExposeErrors = view.querySelector('#chkRatingsExposeErrors');
    var btnClearRatingsCache = view.querySelector('#btnClearRatingsCache');
    var lblRatingsClearStatus = view.querySelector('#lblRatingsClearStatus');
    var ratingsHealthLink = view.querySelector('#ratingsHealthLink');

    function clampRatingsInt(raw, fallback, min, max) {
        var parsed = parseInt(raw, 10);
        if (isNaN(parsed)) {
            return fallback;
        }
        return Math.min(max, Math.max(min, parsed));
    }

    function syncRatingsWebInjection(checked) {
        if (chkRatingsEnableWebInjection) {
            chkRatingsEnableWebInjection.checked = checked;
        }
        if (chkWebRatingsInjection) {
            chkWebRatingsInjection.checked = checked;
        }
    }

    if (chkRatingsEnableWebInjection) {
        chkRatingsEnableWebInjection.addEventListener('change', function () {
            syncRatingsWebInjection(chkRatingsEnableWebInjection.checked);
        });
    }

    if (chkWebRatingsInjection) {
        chkWebRatingsInjection.addEventListener('change', function () {
            syncRatingsWebInjection(chkWebRatingsInjection.checked);
        });
    }

    function updateRatingsHealthLink() {
        if (!ratingsHealthLink) {
            return;
        }
        var url = (window.ApiClient && typeof window.ApiClient.getUrl === 'function')
            ? window.ApiClient.getUrl('Ratings/v1/health')
            : '/Ratings/v1/health';
        ratingsHealthLink.href = url;
        ratingsHealthLink.textContent = url;
    }

    function loadRatingsConfig(config) {
        var ratings = (config && config.Ratings) ? config.Ratings : {};
        txtRatingsMdbListApiKey.value = ratings.MdbListApiKey || '';
        txtRatingsTmdbApiKey.value = ratings.TmdbApiKey || '';
        txtRatingsKinopoiskApiKey.value = ratings.KinopoiskApiKey || '';
        chkRatingsEnableMdbList.checked = ratings.EnableMdbList !== false;
        chkRatingsEnableTmdb.checked = ratings.EnableTmdb !== false;
        chkRatingsEnableAniList.checked = ratings.EnableAniList === true;
        chkRatingsEnableKinopoisk.checked = ratings.EnableKinopoisk === true;
        chkRatingsEnableDouban.checked = ratings.EnableDouban === true;
        chkRatingsEnableAllocine.checked = ratings.EnableAllocine === true;
        chkRatingsEnableCertifications.checked = ratings.EnableCertifications === true;
        chkRatingsEnableEpisodeRatings.checked = ratings.EnableEpisodeRatings !== false;
        syncRatingsWebInjection(ratings.EnableWebInjection === true);
        chkRatingsHideBuiltIn.checked = ratings.HideBuiltInRatings !== false;
        chkRatingsShowTooltip.checked = ratings.ShowSourceTooltip !== false;
        txtRatingsMaxPerItem.value = clampRatingsInt(ratings.MaxRatingsPerItem, 6, 1, 20);
        txtRatingsCacheMinutes.value = clampRatingsInt(ratings.CacheMinutes, 720, 0, 43200);
        txtRatingsCacheRetentionDays.value = clampRatingsInt(ratings.CacheRetentionDays, 30, 1, 365);
        txtRatingsMaxCacheEntries.value = clampRatingsInt(ratings.MaxCacheEntries, 20000, 500, 100000);
        txtRatingsPrewarmMaxItems.value = clampRatingsInt(ratings.PrewarmMaxItems, 200, 10, 5000);
        txtRatingsPrewarmConcurrency.value = clampRatingsInt(ratings.PrewarmConcurrency, 2, 1, 5);
        txtRatingsTimeoutSeconds.value = clampRatingsInt(ratings.TimeoutSeconds, 8, 2, 60);
        txtRatingsEnrichmentGraceMs.value = clampRatingsInt(ratings.EnrichmentGraceMs, 1200, 0, 15000);
        txtRatingsHttpProxy.value = ratings.HttpProxy || '';
        txtRatingsFailureThreshold.value = clampRatingsInt(ratings.FailureThreshold, 3, 1, 20);
        txtRatingsCooldownMinutes.value = clampRatingsInt(ratings.CooldownMinutes, 10, 1, 1440);
        txtRatingsRateLimitPerMinute.value = clampRatingsInt(ratings.RateLimitPerMinute, 120, 0, 6000);
        chkRatingsRequireAuth.checked = ratings.RequireAuthentication !== false;
        chkRatingsExposeErrors.checked = ratings.ExposeErrors === true;
        updateRatingsHealthLink();
    }

    function collectRatingsConfig(config) {
        var ratings = (config && config.Ratings) ? config.Ratings : {};
        ratings.MdbListApiKey = txtRatingsMdbListApiKey.value.trim();
        ratings.TmdbApiKey = txtRatingsTmdbApiKey.value.trim();
        ratings.KinopoiskApiKey = txtRatingsKinopoiskApiKey.value.trim();
        ratings.EnableMdbList = chkRatingsEnableMdbList.checked;
        ratings.EnableTmdb = chkRatingsEnableTmdb.checked;
        ratings.EnableAniList = chkRatingsEnableAniList.checked;
        ratings.EnableKinopoisk = chkRatingsEnableKinopoisk.checked;
        ratings.EnableDouban = chkRatingsEnableDouban.checked;
        ratings.EnableAllocine = chkRatingsEnableAllocine.checked;
        ratings.EnableCertifications = chkRatingsEnableCertifications.checked;
        ratings.EnableEpisodeRatings = chkRatingsEnableEpisodeRatings.checked;
        ratings.EnableWebInjection = chkRatingsEnableWebInjection.checked;
        ratings.HideBuiltInRatings = chkRatingsHideBuiltIn.checked;
        ratings.ShowSourceTooltip = chkRatingsShowTooltip.checked;
        ratings.MaxRatingsPerItem = clampRatingsInt(txtRatingsMaxPerItem.value, 6, 1, 20);
        ratings.CacheMinutes = clampRatingsInt(txtRatingsCacheMinutes.value, 720, 0, 43200);
        ratings.CacheRetentionDays = clampRatingsInt(txtRatingsCacheRetentionDays.value, 30, 1, 365);
        ratings.MaxCacheEntries = clampRatingsInt(txtRatingsMaxCacheEntries.value, 20000, 500, 100000);
        ratings.PrewarmMaxItems = clampRatingsInt(txtRatingsPrewarmMaxItems.value, 200, 10, 5000);
        ratings.PrewarmConcurrency = clampRatingsInt(txtRatingsPrewarmConcurrency.value, 2, 1, 5);
        ratings.TimeoutSeconds = clampRatingsInt(txtRatingsTimeoutSeconds.value, 8, 2, 60);
        ratings.EnrichmentGraceMs = clampRatingsInt(txtRatingsEnrichmentGraceMs.value, 1200, 0, 15000);
        ratings.HttpProxy = txtRatingsHttpProxy.value.trim();
        ratings.FailureThreshold = clampRatingsInt(txtRatingsFailureThreshold.value, 3, 1, 20);
        ratings.CooldownMinutes = clampRatingsInt(txtRatingsCooldownMinutes.value, 10, 1, 1440);
        ratings.RateLimitPerMinute = clampRatingsInt(txtRatingsRateLimitPerMinute.value, 120, 0, 6000);
        ratings.RequireAuthentication = chkRatingsRequireAuth.checked;
        ratings.ExposeErrors = chkRatingsExposeErrors.checked;
        txtRatingsMaxPerItem.value = ratings.MaxRatingsPerItem;
        txtRatingsCacheMinutes.value = ratings.CacheMinutes;
        txtRatingsCacheRetentionDays.value = ratings.CacheRetentionDays;
        txtRatingsMaxCacheEntries.value = ratings.MaxCacheEntries;
        txtRatingsPrewarmMaxItems.value = ratings.PrewarmMaxItems;
        txtRatingsPrewarmConcurrency.value = ratings.PrewarmConcurrency;
        txtRatingsTimeoutSeconds.value = ratings.TimeoutSeconds;
        txtRatingsEnrichmentGraceMs.value = ratings.EnrichmentGraceMs;
        txtRatingsFailureThreshold.value = ratings.FailureThreshold;
        txtRatingsCooldownMinutes.value = ratings.CooldownMinutes;
        txtRatingsRateLimitPerMinute.value = ratings.RateLimitPerMinute;
        return ratings;
    }

    if (btnClearRatingsCache) {
        btnClearRatingsCache.addEventListener('click', function () {
            btnClearRatingsCache.disabled = true;
            if (lblRatingsClearStatus) {
                lblRatingsClearStatus.classList.remove('is-error');
                lblRatingsClearStatus.textContent = t('ratings.clearingCache');
            }

            ApiClient.ajax({
                url: ApiClient.getUrl('Ratings/v1/cache/clear'),
                type: 'POST',
                dataType: 'json'
            }).then(function (data) {
                if (window.jellyfinRatings && typeof window.jellyfinRatings.clearClientCache === 'function') {
                    window.jellyfinRatings.clearClientCache();
                }
                if (lblRatingsClearStatus) {
                    lblRatingsClearStatus.classList.remove('is-error');
                    lblRatingsClearStatus.textContent = t('ratings.clearedCache', (data && data.cleared) || 0);
                }
            }).catch(function () {
                if (lblRatingsClearStatus) {
                    lblRatingsClearStatus.classList.add('is-error');
                    lblRatingsClearStatus.textContent = t('ratings.clearCacheFailed');
                }
            }).finally(function () {
                btnClearRatingsCache.disabled = false;
            });
        });
    }
