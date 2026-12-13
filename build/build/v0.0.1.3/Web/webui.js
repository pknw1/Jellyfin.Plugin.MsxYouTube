(function () {
    'use strict';

    // Used until the server tells us which MSX web app address is configured.
    var defaultMsxWebAppUrl = 'https://msx.benzac.de';

    // ---- Where we are and how we are allowed in --------------------------------

    // This page lives at <server>/msx/youtube/webui, so everything before that is the server's base path
    // (empty unless Jellyfin runs under a base URL such as /jellyfin).
    var serverBasePath = window.location.pathname.substring(0, window.location.pathname.indexOf('/msx/youtube/'));

    // Either the plugin's access key is in this page's address (?key=...), or, when the page is shown
    // inside Jellyfin on the same address, we borrow the logged-in user's token.
    var accessKey = new URLSearchParams(window.location.search).get('key') || '';
    var jellyfinToken = readJellyfinToken();

    function readJellyfinToken() {
        try {
            var credentials = JSON.parse(window.localStorage.getItem('jellyfin_credentials') || '{}');
            var servers = credentials.Servers || [];
            for (var index = 0; index < servers.length; index++) {
                if (servers[index].AccessToken) {
                    return servers[index].AccessToken;
                }
            }
        } catch (error) {
            // Storage unavailable or unreadable: fall back to the access key only.
        }
        return '';
    }

    // ---- Page elements and state ------------------------------------------------

    function element(id) { return document.getElementById(id); }

    var landingView = element('landingView');
    var contentView = element('contentView');
    var contentGrid = element('contentGrid');
    var contentHeadline = element('contentHeadline');
    var statusElement = element('status');
    var playerOverlay = element('playerOverlay');
    var playerFrame = element('playerFrame');
    var playerTitle = element('playerTitle');
    var optionsButton = element('optionsButton');
    var modal = element('modal');
    var playAllButton = element('playAllButton');
    var previousButton = element('previousButton');
    var nextButton = element('nextButton');

    // URLs of the content pages visited; the last one is on screen.
    var visitedUrls = [];

    // Videos on the current content page, so Previous/Next and Options can use them.
    var videosOnPage = [];
    var currentVideoIndex = -1;

    var msxWebAppUrl = defaultMsxWebAppUrl;

    function setStatus(message) {
        statusElement.textContent = message || '';
    }

    // ---- Talking to the plugin's endpoints --------------------------------------

    function apiUrl(path, parameters) {
        var query = Object.keys(parameters || {}).map(function (name) {
            return encodeURIComponent(name) + '=' + encodeURIComponent(parameters[name]);
        }).join('&');
        return serverBasePath + '/msx/youtube/' + path + (query ? '?' + query : '');
    }

    // Loads JSON from one of our endpoints. Links built by the server are absolute, so they are
    // re-pointed at this page's own origin (this keeps proxies and https happy).
    function fetchJson(url) {
        var target = new URL(url, window.location.origin);
        var marker = '/msx/youtube/';
        var markerIndex = target.pathname.indexOf(marker);
        var localPath = markerIndex >= 0 ? serverBasePath + target.pathname.substring(markerIndex) : target.pathname;

        var requestUrl = new URL(localPath + target.search, window.location.origin);
        if (accessKey && !requestUrl.searchParams.has('key')) {
            requestUrl.searchParams.set('key', accessKey);
        }

        var headers = jellyfinToken ? { 'X-Emby-Token': jellyfinToken } : {};
        return fetch(requestUrl.toString(), { headers: headers }).then(function (response) {
            if (!response.ok) {
                throw new Error(String(response.status));
            }
            return response.json();
        });
    }

    function describeError(error) {
        if (error && error.message === '401') {
            return 'Not authorised. Open this page while logged in to Jellyfin, or add ?key=<access key> to its address.';
        }
        return 'Something went wrong. Check the YouTube API key and daily quota in the plugin settings.';
    }

    // ---- Landing view: channel and playlist cards -------------------------------

    function showLanding() {
        visitedUrls = [];
        contentView.hidden = true;
        landingView.hidden = false;
        loadLanding();
    }

    function loadLanding() {
        Promise.all([fetchJson(apiUrl('web/channels')), fetchJson(apiUrl('web/playlists'))])
            .then(function (results) {
                renderChannelCards(results[0]);
                renderPlaylistCards(results[1]);
                setStatus('');
            })
            .catch(function (error) { setStatus(describeError(error)); });
    }

    function renderChannelCards(channels) {
        var row = element('channelCards');
        row.innerHTML = '';
        if (channels.length === 0) {
            row.appendChild(createMessage('No saved channels yet. Search for a channel and save it.'));
            return;
        }
        channels.forEach(function (channel) {
            row.appendChild(createCard(channel.name, '', channel.thumbnailUrl, '\u25B6', function () {
                loadContent(apiUrl('channel/' + encodeURIComponent(channel.channelId), {
                    name: channel.name,
                    thumb: channel.thumbnailUrl
                }), true);
            }));
        });
    }

    function renderPlaylistCards(playlists) {
        var row = element('playlistCards');
        row.innerHTML = '';
        if (playlists.length === 0) {
            row.appendChild(createMessage('No playlists yet. Use "Add playlist" to create one.'));
            return;
        }
        playlists.forEach(function (playlist) {
            row.appendChild(createCard(playlist.name, playlist.videoCount + ' video(s)', playlist.thumbnailUrl, '\u2630', function () {
                loadContent(apiUrl('myplaylist/' + encodeURIComponent(playlist.id)), true);
            }));
        });
    }

    function createMessage(text) {
        var message = document.createElement('div');
        message.className = 'emptyMessage';
        message.textContent = text;
        return message;
    }

    // A library-style card. Text is set with textContent so names can never inject HTML.
    function createCard(title, subtitle, imageUrl, placeholderGlyph, onActivate) {
        var card = document.createElement('div');
        card.className = 'card';
        card.tabIndex = 0;

        var image = document.createElement('div');
        image.className = 'cardImage';
        if (imageUrl) {
            image.style.backgroundImage = 'url("' + imageUrl.replace(/"/g, '%22') + '")';
        } else {
            image.textContent = placeholderGlyph;
        }
        card.appendChild(image);

        var titleElement = document.createElement('div');
        titleElement.className = 'cardTitle';
        titleElement.textContent = title || '';
        card.appendChild(titleElement);

        if (subtitle) {
            var subtitleElement = document.createElement('div');
            subtitleElement.className = 'cardSubtitle';
            subtitleElement.textContent = subtitle;
            card.appendChild(subtitleElement);
        }

        card.addEventListener('click', onActivate);
        card.addEventListener('keydown', function (event) {
            if (event.key === 'Enter') { onActivate(); }
        });
        return card;
    }

    // ---- Landing buttons ----------------------------------------------------------

    function startSearch(searchType, label) {
        var query = window.prompt('Search ' + label);
        if (query && query.trim()) {
            loadContent(apiUrl('search', { type: searchType, q: query.trim() }), true);
        }
    }

    element('searchChannelsButton').addEventListener('click', function () { startSearch('channel', 'channels'); });
    element('searchVideosButton').addEventListener('click', function () { startSearch('video', 'videos'); });
    element('searchPlaylistsButton').addEventListener('click', function () { startSearch('playlist', 'playlists'); });

    element('addPlaylistButton').addEventListener('click', function () {
        var name = window.prompt('Name for the new playlist');
        if (name && name.trim()) {
            fetchJson(apiUrl('playlists/create', { name: name.trim() }))
                .then(loadLanding)
                .catch(function (error) { setStatus(describeError(error)); });
        }
    });

    // ---- Content view: renders the plugin's MSX pages as a grid -------------------

    function loadContent(url, addToHistory) {
        setStatus('Loading...');
        fetchJson(url).then(function (msxPage) {
            if (addToHistory) {
                visitedUrls.push(url);
            }
            setStatus('');
            landingView.hidden = true;
            contentView.hidden = false;
            renderContent(msxPage);
        }).catch(function (error) { setStatus(describeError(error)); });
    }

    function renderContent(msxPage) {
        contentHeadline.textContent = msxPage.headline || '';
        if (msxPage.msxWebAppUrl) {
            msxWebAppUrl = msxPage.msxWebAppUrl;
        }

        contentGrid.innerHTML = '';
        videosOnPage = [];
        (msxPage.items || []).forEach(function (item) {
            contentGrid.appendChild(createTile(item));
        });

        // "Play all" is offered whenever the page has videos (channel uploads, playlists, search results).
        playAllButton.hidden = videosOnPage.length === 0;
    }

    // Material icon names do not exist on this standalone page, so a few common ones get a symbol.
    var iconGlyphs = {
        'search': '\uD83D\uDD0D', 'subscriptions': '\u25B6', 'video-library': '\u25B6', 'playlist-play': '\u2630',
        'queue-music': '\u2630', 'playlist-add': '\uFF0B', 'add': '\uFF0B', 'add-circle': '\uFF0B',
        'remove-circle': '\uFF0D', 'navigate-next': '\u203A', 'check': '\u2713', 'delete': '\u2715',
        'info': 'i', 'edit': '\u270E', 'clear': '\u2715', 'block': '\u2298', 'filter-list': '\u2261'
    };

    function createTile(item) {
        var videoId = extractVideoId(item.action || '');
        var panelAction = (item.properties || {})['button:content:action'] || null;

        var videoIndex = -1;
        if (videoId) {
            videosOnPage.push({ id: videoId, title: item.title || '', action: item.action, panelAction: panelAction });
            videoIndex = videosOnPage.length - 1;
        }

        var tile = createCard(
            item.title,
            item.titleFooter,
            item.image,
            iconGlyphs[item.icon] || '\u25CF',
            function () { handleAction(item.action || '', videoIndex); });

        // The "info" button MSX shows while watching is shown on the tile here.
        if (panelAction) {
            var infoButton = document.createElement('button');
            infoButton.type = 'button';
            infoButton.className = 'infoButton';
            infoButton.title = 'Options';
            infoButton.textContent = 'i';
            infoButton.addEventListener('click', function (event) {
                event.stopPropagation();
                handleAction(panelAction, -1);
            });
            tile.querySelector('.cardImage').appendChild(infoButton);
        }

        return tile;
    }

    element('backButton').addEventListener('click', function () {
        if (visitedUrls.length > 1) {
            visitedUrls.pop();
            loadContent(visitedUrls[visitedUrls.length - 1], false);
        } else {
            showLanding();
        }
    });

    // ---- Actions (the MSX action strings the server sends) ------------------------

    function extractVideoId(action) {
        if (action.indexOf('video:plugin:') !== 0) { return null; }
        var match = /[?&]id=([^&]+)/.exec(action);
        return match ? decodeURIComponent(match[1]) : null;
    }

    function handleAction(action, videoIndex) {
        if (!action) { return; }

        // Closes the options pop-up.
        if (action === 'back') {
            closeModal();
            return;
        }

        // Side panel defined inline: panel:json:BASE64
        if (action.indexOf('panel:json:') === 0) {
            showPanel(decodePanel(action.substring('panel:json:'.length)));
            return;
        }

        // Side panel loaded from our server: panel:URL
        if (action.indexOf('panel:') === 0) {
            fetchJson(action.substring('panel:'.length)).then(showPanel)
                .catch(function (error) { setStatus(describeError(error)); });
            return;
        }

        // "Type something" tiles: content:request:interaction:URL|type|lang|headline@input-page
        var inputMatch = /^content:request:interaction:(.*)@https?:\/\/msx\.benzac\.de\/interaction\/input\.html$/.exec(action);
        if (inputMatch) {
            var parts = inputMatch[1].split('|');
            var typedText = window.prompt(parts[3] || 'Enter text');
            if (typedText && typedText.trim()) {
                closeModal();
                loadContent(parts[0].replace('{INPUT}', encodeURIComponent(typedText.trim())), true);
            }
            return;
        }

        // Normal navigation: content:URL (also closes the player and pop-up, e.g. for "Open channel")
        if (action.indexOf('content:') === 0) {
            closeModal();
            closePlayer();
            loadContent(action.substring('content:'.length), true);
            return;
        }

        // Video tiles: video:plugin:PLAYER?id=VIDEO_ID
        if (videoIndex >= 0) {
            playVideo(videoIndex);
        }
    }

    // ---- Options pop-up ------------------------------------------------------------

    function decodePanel(base64Json) {
        try {
            return JSON.parse(decodeURIComponent(escape(atob(base64Json))));
        } catch (error) {
            return { headline: 'Options', items: [] };
        }
    }

    function showPanel(panel) {
        element('modalHeadline').textContent = panel.headline || 'Options';

        var list = element('modalList');
        list.innerHTML = '';
        (panel.items || []).forEach(function (panelItem) {
            var button = document.createElement('button');
            button.type = 'button';
            button.className = 'button secondary';
            button.textContent = panelItem.label || panelItem.title || '';
            button.addEventListener('click', function () { handleAction(panelItem.action, -1); });
            list.appendChild(button);
        });

        modal.hidden = false;
    }

    function closeModal() {
        modal.hidden = true;
    }

    element('closeModalButton').addEventListener('click', closeModal);
    modal.addEventListener('click', function (event) {
        if (event.target === modal) { closeModal(); }
    });

    // ---- Player --------------------------------------------------------------------

    function playVideo(index) {
        if (index < 0 || index >= videosOnPage.length) { return; }
        currentVideoIndex = index;
        var video = videosOnPage[index];
        playerTitle.textContent = video.title;
        optionsButton.hidden = !video.panelAction;
        previousButton.hidden = false;
        nextButton.hidden = false;

        // Embedding YouTube directly fails with error 153, so load the MSX web app in the iframe and
        // give it a one-page definition that runs the same player action the MSX route uses.
        var playerDefinition = {
            type: 'pages',
            pages: [{
                action: video.action,
                items: [{ layout: '0,0,12,6', type: 'default' }]
            }]
        };

        // btoa() only handles Latin-1, so go through UTF-8 first to be safe with any characters.
        var base64Definition = btoa(unescape(encodeURIComponent(JSON.stringify(playerDefinition))));

        playerFrame.src = msxWebAppUrl.replace(/\/+$/, '') +
            '/?start=content:json:' + encodeURIComponent(base64Definition);
        playerOverlay.hidden = false;
    }

    function closePlayer() {
        playerFrame.src = 'about:blank';
        playerOverlay.hidden = true;
    }

    // "Play all": the server keeps the list of video IDs under a random session ID and serves one MSX
    // "pages" definition per video. Each page auto-plays its video, and its full-screen item loads the
    // next page when selected (the Next button, inside the MSX iframe).
    function playAll() {
        var videoIds = videosOnPage.map(function (video) { return video.id; });
        if (videoIds.length === 0) { return; }

        setStatus('Starting playback...');
        fetchJson(apiUrl('web/playsession', { videos: videoIds.join(',') })).then(function (session) {
            setStatus('');
            playerTitle.textContent = 'Playing ' + session.videoCount + ' videos. When one ends, select the picture to play the next.';

            // The MSX page moves between videos on its own, so this page cannot know which one is showing.
            // Previous/Next/Options would go out of step, so they are hidden in this mode.
            previousButton.hidden = true;
            nextButton.hidden = true;
            optionsButton.hidden = true;

            playerFrame.src = msxWebAppUrl.replace(/\/+$/, '') + '/?start=content:' + encodeURIComponent(session.firstUrl);
            playerOverlay.hidden = false;
        }).catch(function (error) { setStatus(describeError(error)); });
    }

    playAllButton.addEventListener('click', playAll);

    element('previousButton').addEventListener('click', function () { playVideo(currentVideoIndex - 1); });
    element('nextButton').addEventListener('click', function () { playVideo(currentVideoIndex + 1); });
    element('closePlayerButton').addEventListener('click', closePlayer);

    // The same options panel MSX shows while watching: open the channel, save to a playlist.
    optionsButton.addEventListener('click', function () {
        var video = videosOnPage[currentVideoIndex];
        if (video && video.panelAction) { handleAction(video.panelAction, -1); }
    });

    document.addEventListener('keydown', function (event) {
        if (event.key !== 'Escape') { return; }
        if (!modal.hidden) {
            closeModal();
        } else if (!playerOverlay.hidden) {
            closePlayer();
        }
    });

    // ---- Start ---------------------------------------------------------------------

    showLanding();
})();
