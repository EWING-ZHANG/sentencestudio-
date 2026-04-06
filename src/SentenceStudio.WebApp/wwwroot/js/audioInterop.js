// Audio playback interop for server-side Blazor
window.audioInterop = {
    _player: null,
    _objectUrl: null,
    _timeupdateRef: null,
    _playbackFallbackRef: null,
    _endedHandler: null,
    _pauseHandler: null,
    _timeupdateHandler: null,
    _ready: false,
    _endedNotified: false,

    _ensurePlayer: function () {
        if (this._player) {
            return this._player;
        }

        var audio = new Audio();
        audio.preload = 'auto';
        audio.playsInline = true;
        audio.setAttribute('playsinline', '');
        this._player = audio;
        return audio;
    },

    _revokeObjectUrl: function () {
        if (!this._objectUrl) {
            return;
        }

        URL.revokeObjectURL(this._objectUrl);
        this._objectUrl = null;
    },

    _clearSource: function () {
        var player = this._ensurePlayer();

        try {
            player.pause();
        } catch (e) {
            console.debug('[audioInterop] pause during clearSource failed:', e);
        }

        player.removeAttribute('src');
        player.src = '';
        this._revokeObjectUrl();
        this._ready = false;
        this._endedNotified = false;
    },

    _setSourceFromBase64: function (base64Data, mimeType) {
        var player = this._ensurePlayer();
        this._clearSource();

        try {
            var binary = window.atob(base64Data);
            var bytes = new Uint8Array(binary.length);
            for (var i = 0; i < binary.length; i++) {
                bytes[i] = binary.charCodeAt(i);
            }

            var blob = new Blob([bytes], { type: mimeType || 'audio/mpeg' });
            this._objectUrl = URL.createObjectURL(blob);
            player.src = this._objectUrl;
            player.load();
            return player;
        } catch (e) {
            console.error('[audioInterop] Failed to prepare audio source:', e);
            this._clearSource();
            return null;
        }
    },

    _notifyPlaybackEnded: function (dotNetRef) {
        if (this._endedNotified) {
            return;
        }

        this._endedNotified = true;
        if (dotNetRef) {
            dotNetRef.invokeMethodAsync('OnJsPlaybackEnded');
        }

        this.stopTimeTracking();
    },

    playFromBase64: async function (base64Data, mimeType) {
        this.stop();
        try {
            var audio = this._setSourceFromBase64(base64Data, mimeType);
            if (!audio) {
                return false;
            }

            audio.addEventListener('canplaythrough', function () {
                window.audioInterop._ready = true;
            }, { once: true });
            await audio.play();
            return true;
        } catch (e) {
            console.error("Audio playback failed:", e);
            return false;
        }
    },

    loadFromBase64: function (base64Data, mimeType) {
        var self = this;
        this.stop();
        return new Promise(function (resolve) {
            try {
                var audio = self._setSourceFromBase64(base64Data, mimeType);
                if (!audio) {
                    resolve(0);
                    return;
                }

                var resolved = false;
                var timeoutRef = null;

                function finish(duration) {
                    if (resolved) {
                        return;
                    }

                    resolved = true;
                    if (timeoutRef) {
                        window.clearTimeout(timeoutRef);
                    }

                    audio.removeEventListener('loadedmetadata', onReady);
                    audio.removeEventListener('durationchange', onReady);
                    audio.removeEventListener('canplaythrough', onReady);
                    audio.removeEventListener('error', onError);
                    resolve(duration);
                }

                function onReady() {
                    var duration = Number.isFinite(audio.duration) ? audio.duration : 0;
                    if (duration > 0) {
                        self._ready = true;
                        console.log("[audioInterop] Audio ready, duration:", duration);
                        finish(duration);
                    }
                }

                function onError(e) {
                    console.error("[audioInterop] Audio load error:", e);
                    finish(0);
                }

                audio.addEventListener('loadedmetadata', onReady);
                audio.addEventListener('durationchange', onReady);
                audio.addEventListener('canplaythrough', onReady);
                audio.addEventListener('error', onError);

                timeoutRef = window.setTimeout(function () {
                    var duration = Number.isFinite(audio.duration) ? audio.duration : 0;
                    if (duration > 0) {
                        self._ready = true;
                    }

                    finish(duration);
                }, 1800);
            } catch (e) {
                console.error("Audio load failed:", e);
                resolve(0);
            }
        });
    },

    play: async function () {
        if (this._player) {
            try {
                await this._player.play();
                return true;
            } catch (e) {
                console.error("[audioInterop] play() rejected:", e);
            }
        }

        return false;
    },

    pause: function () {
        if (this._player) {
            this._player.pause();
        }
    },

    seekTo: function (timeSeconds) {
        if (this._player) {
            try {
                this._player.currentTime = timeSeconds;
            } catch (e) {
                console.warn("[audioInterop] seekTo failed:", e);
            }
        }
    },

    getCurrentTime: function () {
        return this._player ? this._player.currentTime : 0;
    },

    getDuration: function () {
        return this._player ? this._player.duration : 0;
    },

    isPlaying: function () {
        return this._player ? !this._player.paused && !this._player.ended : false;
    },

    startTimeTracking: function (dotNetRef, intervalMs) {
        this.stopTimeTracking();
        if (!this._player) return;

        var self = this;
        var player = this._player;
        this._endedNotified = false;

        this._timeupdateHandler = function () {
            dotNetRef.invokeMethodAsync('OnJsTimeUpdate', player.currentTime);
        };

        this._endedHandler = function () {
            self._notifyPlaybackEnded(dotNetRef);
        };

        this._pauseHandler = function () {
            if (!player || !Number.isFinite(player.duration) || player.duration <= 0) {
                return;
            }

            if (player.ended || player.currentTime >= Math.max(0, player.duration - 0.12)) {
                self._notifyPlaybackEnded(dotNetRef);
            }
        };

        player.addEventListener('timeupdate', this._timeupdateHandler);
        player.addEventListener('ended', this._endedHandler);
        player.addEventListener('pause', this._pauseHandler);

        if (Number.isFinite(player.duration) && player.duration > 0) {
            this._playbackFallbackRef = setTimeout(function () {
                self._notifyPlaybackEnded(dotNetRef);
            }, Math.max(1800, Math.ceil(player.duration * 1000) + 1800));
        }

        this._timeupdateRef = setInterval(function () {
            if (self._player && !self._player.paused) {
                dotNetRef.invokeMethodAsync('OnJsTimeUpdate', self._player.currentTime);
            }

            if (self._player &&
                Number.isFinite(self._player.duration) &&
                self._player.duration > 0 &&
                self._player.currentTime >= Math.max(0, self._player.duration - 0.12)) {
                self._notifyPlaybackEnded(dotNetRef);
            }
        }, intervalMs || 80);
    },

    stopTimeTracking: function () {
        if (this._timeupdateRef) {
            clearInterval(this._timeupdateRef);
            this._timeupdateRef = null;
        }
        if (this._playbackFallbackRef) {
            clearTimeout(this._playbackFallbackRef);
            this._playbackFallbackRef = null;
        }
        if (this._player) {
            if (this._timeupdateHandler) {
                this._player.removeEventListener('timeupdate', this._timeupdateHandler);
            }
            if (this._endedHandler) {
                this._player.removeEventListener('ended', this._endedHandler);
            }
            if (this._pauseHandler) {
                this._player.removeEventListener('pause', this._pauseHandler);
            }
        }
        this._timeupdateHandler = null;
        this._endedHandler = null;
        this._pauseHandler = null;
    },

    stop: function () {
        this.stopTimeTracking();
        this._clearSource();
    }
};
