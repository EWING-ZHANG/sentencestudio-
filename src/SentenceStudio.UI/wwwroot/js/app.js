// SentenceStudio Blazor JS Interop Module
// Chart.js and Tom Select integration

const charts = {};
const tomSelects = {};

/**
 * Create a Chart.js doughnut chart.
 * @param {string} canvasId - Canvas element ID
 * @param {string[]} labels - Data labels
 * @param {number[]} values - Data values
 * @param {string[]} colors - Background colors
 */
export function createDoughnutChart(canvasId, labels, values, colors) {
    const canvas = document.getElementById(canvasId);
    if (!canvas) return;

    // Destroy existing chart if any
    if (charts[canvasId]) {
        charts[canvasId].destroy();
    }

    charts[canvasId] = new Chart(canvas, {
        type: 'doughnut',
        data: {
            labels: labels,
            datasets: [{
                data: values,
                backgroundColor: colors,
                borderWidth: 0,
                hoverOffset: 4
            }]
        },
        options: {
            responsive: true,
            maintainAspectRatio: false,
            cutout: '65%',
            plugins: {
                legend: {
                    position: 'bottom',
                    labels: {
                        color: getComputedStyle(document.documentElement)
                            .getPropertyValue('--ss-text-secondary').trim() || '#C6D0E7',
                        padding: 12,
                        usePointStyle: true,
                        pointStyleWidth: 10
                    }
                }
            }
        }
    });
}

/**
 * Update chart data.
 * @param {string} canvasId - Canvas element ID
 * @param {number[]} values - New data values
 */
export function updateChartData(canvasId, values) {
    if (charts[canvasId]) {
        charts[canvasId].data.datasets[0].data = values;
        charts[canvasId].update();
    }
}

/**
 * Initialize a Tom Select combobox with optional Blazor callback.
 * @param {string} elementId - Select element ID
 * @param {object[]} options - Options array [{value, text}]
 * @param {boolean} multiple - Allow multiple selection
 * @param {object} dotNetRef - Optional DotNet object reference for change callback
 * @param {string} callbackMethod - Optional method name to invoke on change
 */
export function initTomSelect(elementId, options, multiple, dotNetRef, callbackMethod) {
    const el = document.getElementById(elementId);
    if (!el) return;

    // Destroy existing instance
    if (tomSelects[elementId]) {
        tomSelects[elementId].destroy();
    }

    tomSelects[elementId] = new TomSelect(el, {
        options: options,
        maxItems: multiple ? null : 1,
        plugins: multiple ? ['remove_button'] : [],
        create: false,
        allowEmptyOption: true
    });

    if (dotNetRef && callbackMethod) {
        tomSelects[elementId].on('change', function() {
            const val = tomSelects[elementId].getValue();
            const values = Array.isArray(val) ? val : (val ? [val] : []);
            dotNetRef.invokeMethodAsync(callbackMethod, values);
        });
    }
}

/**
 * Get selected values from Tom Select.
 * @param {string} elementId - Select element ID
 * @returns {string[]} Selected values
 */
export function getTomSelectValues(elementId) {
    if (tomSelects[elementId]) {
        const val = tomSelects[elementId].getValue();
        return Array.isArray(val) ? val : [val];
    }
    return [];
}

/**
 * Set selected values on a Tom Select instance.
 * @param {string} elementId - Select element ID
 * @param {string[]} values - Values to select
 */
export function setTomSelectValues(elementId, values) {
    if (tomSelects[elementId]) {
        tomSelects[elementId].clear(true);
        if (values && values.length > 0) {
            values.forEach(v => tomSelects[elementId].addItem(v, true));
        }
    }
}

/**
 * Destroy a Tom Select instance.
 * @param {string} elementId - Select element ID
 */
export function destroyTomSelect(elementId) {
    if (tomSelects[elementId]) {
        tomSelects[elementId].destroy();
        delete tomSelects[elementId];
    }
}

/**
 * Apply theme to the HTML element.
 * Sets both data-bs-theme (light/dark) and data-ss-theme (color palette).
 * @param {string} theme - Theme name (seoul-pop, ocean, forest, sunset, monochrome)
 * @param {string} mode - Mode (light or dark)
 */
const BOOTSTRAP_CDN = 'https://cdn.jsdelivr.net/npm/bootstrap@5.3.3/dist/css/bootstrap.min.css';
const BOOTSWATCH_THEMES = ['flatly', 'sketchy', 'slate', 'vapor', 'brite'];

export function applyTheme(theme, mode) {
    const html = document.documentElement;
    html.setAttribute('data-bs-theme', mode);
    html.setAttribute('data-ss-theme', theme);

    // Swap Bootstrap CSS for Bootswatch themes
    const link = document.getElementById('bootstrap-theme');
    if (link) {
        if (BOOTSWATCH_THEMES.includes(theme)) {
            link.href = `_content/SentenceStudio.UI/css/themes/${theme}.min.css`;
        } else {
            link.href = BOOTSTRAP_CDN;
        }
    }
}

export function setFontScale(scale) {
    document.documentElement.style.setProperty('--ss-font-scale', scale);
}

export function resetScroll() {
    const main = document.querySelector('.main-content');
    if (main) main.scrollTop = 0;
}

export function scrollElementToBottom(element) {
    if (!element) {
        return;
    }

    element.scrollTop = element.scrollHeight;
}

/**
 * Show a confirm dialog using a Bootstrap modal instead of native confirm()
 * to avoid the ugly app://0.0.0.1 origin in WebView.
 */
export function showConfirm(message) {
    return new Promise(resolve => {
        const id = 'ss-confirm-' + Date.now();
        const html = `
            <div class="modal fade" id="${id}" tabindex="-1" data-bs-backdrop="static">
                <div class="modal-dialog modal-dialog-centered modal-sm">
                    <div class="modal-content">
                        <div class="modal-body p-4">
                            <p class="ss-body1 mb-0">${message}</p>
                        </div>
                        <div class="modal-footer border-0 pt-0">
                            <button type="button" class="btn btn-ss-secondary" data-action="cancel">Cancel</button>
                            <button type="button" class="btn btn-ss-danger" data-action="confirm">Delete</button>
                        </div>
                    </div>
                </div>
            </div>`;
        document.body.insertAdjacentHTML('beforeend', html);
        const el = document.getElementById(id);
        const modal = new bootstrap.Modal(el);

        el.querySelector('[data-action="confirm"]').addEventListener('click', () => { modal.hide(); resolve(true); });
        el.querySelector('[data-action="cancel"]').addEventListener('click', () => { modal.hide(); resolve(false); });
        el.addEventListener('hidden.bs.modal', () => { el.remove(); });

        modal.show();
    });
}

function toSpeechLang(language) {
    const normalized = (language || '').toLowerCase();

    if (normalized.startsWith('korean')) return 'ko-KR';
    if (normalized.startsWith('english')) return 'en-US';
    if (normalized.startsWith('spanish')) return 'es-ES';
    if (normalized.startsWith('german')) return 'de-DE';
    if (normalized.startsWith('french')) return 'fr-FR';

    return language || '';
}

function toTranscriptionLanguage(language) {
    const normalized = (language || '').toLowerCase();

    if (normalized.startsWith('korean') || normalized.startsWith('ko')) return 'ko';
    if (normalized.startsWith('english') || normalized.startsWith('en')) return 'en';
    if (normalized.startsWith('spanish') || normalized.startsWith('es')) return 'es';
    if (normalized.startsWith('german') || normalized.startsWith('de')) return 'de';
    if (normalized.startsWith('french') || normalized.startsWith('fr')) return 'fr';

    return '';
}

const conversationSpeech = {
    dotNetRef: null,
    recognition: null,
    language: 'en-US',
    isListening: false,
    isStarting: false,
    manualStop: false,
    permissionState: 'unknown',
    silenceDelayMs: 1700,
    silenceTimer: null,
    finalTranscript: '',
    interimTranscript: '',
    recoveryAttempts: 0,
    maxRecoveryAttempts: 1,
    recoveringFromAudioCapture: false,
    environment: null,
    useRecorderFallback: false,
    warmStream: null,
    listenWatchdogTimer: null,
    mediaRecorder: null,
    recordingStream: null,
    recordingChunks: [],
    recordingMimeType: '',
    recordingStartedAt: 0,
    recordingLastVoiceAt: 0,
    recordingDetectedSpeech: false,
    recorderMonitorFrame: 0,
    recorderMonitorContext: null,
    recorderMonitorAnalyser: null,
    recorderMonitorSource: null
};

function getConversationRecognitionOptions() {
    const environment = conversationSpeech.environment || getConversationEnvironment();

    if (environment.isMobileSafari) {
        return {
            continuous: false,
            interimResults: true,
            startDelayMs: 420
        };
    }

    return {
        continuous: true,
        interimResults: true,
        startDelayMs: 0
    };
}

function invokeConversationCallback(method, ...args) {
    if (!conversationSpeech.dotNetRef) {
        return Promise.resolve();
    }

    try {
        return conversationSpeech.dotNetRef.invokeMethodAsync(method, ...args);
    } catch (error) {
        console.warn(`[conversationSpeech] Failed to invoke ${method}`, error);
        return Promise.resolve();
    }
}

function getSpeechRecognitionCtor() {
    return window.SpeechRecognition || window.webkitSpeechRecognition || null;
}

function supportsConversationRecorderFallback() {
    return !!(
        window.MediaRecorder &&
        navigator.mediaDevices &&
        navigator.mediaDevices.getUserMedia
    );
}

function selectConversationRecorderMimeType() {
    if (!window.MediaRecorder || !window.MediaRecorder.isTypeSupported) {
        return '';
    }

    const candidates = [
        'audio/mp4',
        'audio/webm;codecs=opus',
        'audio/webm',
        'audio/ogg;codecs=opus'
    ];

    return candidates.find(type => window.MediaRecorder.isTypeSupported(type)) || '';
}

function getConversationEnvironment() {
    const userAgent = navigator.userAgent || '';
    const platform = navigator.platform || '';
    const isIOS = /iPad|iPhone|iPod/.test(userAgent) || (platform === 'MacIntel' && navigator.maxTouchPoints > 1);
    const isSafari = /^((?!chrome|android|crios|fxios|edgios).)*safari/i.test(userAgent);

    return {
        isIOS,
        isSafari,
        isMobileSafari: isIOS && isSafari
    };
}

function resetConversationRecognition() {
    if (!conversationSpeech.recognition) {
        return;
    }

    try {
        conversationSpeech.recognition.onstart = null;
        conversationSpeech.recognition.onresult = null;
        conversationSpeech.recognition.onerror = null;
        conversationSpeech.recognition.onend = null;
    } catch (error) {
        console.debug('[conversationSpeech] Failed to reset recognition handlers', error);
    }

    conversationSpeech.recognition = null;
}

function stopWarmConversationMicrophone() {
    if (!conversationSpeech.warmStream) {
        return;
    }

    try {
        conversationSpeech.warmStream.getTracks().forEach(track => track.stop());
    } catch (error) {
        console.debug('[conversationSpeech] Failed to stop warm microphone stream', error);
    }

    conversationSpeech.warmStream = null;
}

async function releaseConversationMicrophoneForRecognition() {
    if (!conversationSpeech.warmStream) {
        return;
    }

    await delay(140);
    stopWarmConversationMicrophone();
    await delay(150);
}

function clearConversationSilenceTimer() {
    if (!conversationSpeech.silenceTimer) {
        return;
    }

    window.clearTimeout(conversationSpeech.silenceTimer);
    conversationSpeech.silenceTimer = null;
}

function clearConversationListenWatchdog() {
    if (!conversationSpeech.listenWatchdogTimer) {
        return;
    }

    window.clearTimeout(conversationSpeech.listenWatchdogTimer);
    conversationSpeech.listenWatchdogTimer = null;
}

function resetConversationTranscriptBuffers() {
    conversationSpeech.finalTranscript = '';
    conversationSpeech.interimTranscript = '';
}

function delay(ms) {
    return new Promise(resolve => window.setTimeout(resolve, ms));
}

function clearConversationRecorderMonitor() {
    if (conversationSpeech.recorderMonitorFrame) {
        window.cancelAnimationFrame(conversationSpeech.recorderMonitorFrame);
        conversationSpeech.recorderMonitorFrame = 0;
    }
}

function cleanupConversationRecorderAudioGraph() {
    clearConversationRecorderMonitor();

    try {
        conversationSpeech.recorderMonitorSource?.disconnect();
    } catch (error) {
        console.debug('[conversationSpeech] Failed to disconnect recorder source', error);
    }

    try {
        conversationSpeech.recorderMonitorAnalyser?.disconnect();
    } catch (error) {
        console.debug('[conversationSpeech] Failed to disconnect recorder analyser', error);
    }

    if (conversationSpeech.recorderMonitorContext) {
        void conversationSpeech.recorderMonitorContext.close().catch(error => {
            console.debug('[conversationSpeech] Failed to close recorder audio context', error);
        });
    }

    conversationSpeech.recorderMonitorContext = null;
    conversationSpeech.recorderMonitorAnalyser = null;
    conversationSpeech.recorderMonitorSource = null;
}

function stopConversationRecordingStream() {
    if (!conversationSpeech.recordingStream) {
        return;
    }

    try {
        conversationSpeech.recordingStream.getTracks().forEach(track => track.stop());
    } catch (error) {
        console.debug('[conversationSpeech] Failed to stop recording stream', error);
    }

    conversationSpeech.recordingStream = null;
}

function cleanupConversationRecorderState() {
    cleanupConversationRecorderAudioGraph();
    stopConversationRecordingStream();
    conversationSpeech.mediaRecorder = null;
    conversationSpeech.recordingChunks = [];
    conversationSpeech.recordingMimeType = '';
    conversationSpeech.recordingStartedAt = 0;
    conversationSpeech.recordingLastVoiceAt = 0;
    conversationSpeech.recordingDetectedSpeech = false;
}

async function uploadConversationRecordingForTranscription(blob) {
    const extension = blob.type.includes('mp4')
        ? 'mp4'
        : blob.type.includes('ogg')
            ? 'ogg'
            : 'webm';

    const file = new File([blob], `conversation-turn.${extension}`, {
        type: blob.type || 'audio/webm'
    });

    const formData = new FormData();
    formData.append('audio', file);

    const language = toTranscriptionLanguage(conversationSpeech.language);
    if (language) {
        formData.append('language', language);
    }

    const response = await fetch('/api/ui/conversation/transcribe', {
        method: 'POST',
        body: formData,
        credentials: 'same-origin'
    });

    const payload = await response.json().catch(async () => ({
        detail: await response.text()
    }));

    if (!response.ok) {
        throw new Error(payload?.detail || payload?.error || `HTTP ${response.status}`);
    }

    return (payload?.text || '').trim();
}

function monitorConversationRecorderInput() {
    if (!conversationSpeech.recorderMonitorAnalyser || !conversationSpeech.mediaRecorder) {
        return;
    }

    const analyser = conversationSpeech.recorderMonitorAnalyser;
    const buffer = new Uint8Array(analyser.fftSize);
    const voiceThreshold = 0.012;
    const hardStopMs = 14000;

    const tick = () => {
        if (!conversationSpeech.mediaRecorder || conversationSpeech.mediaRecorder.state !== 'recording') {
            return;
        }

        analyser.getByteTimeDomainData(buffer);

        let sum = 0;
        for (let i = 0; i < buffer.length; i++) {
            const value = (buffer[i] - 128) / 128;
            sum += value * value;
        }

        const rms = Math.sqrt(sum / buffer.length);
        const now = performance.now();

        if (rms >= voiceThreshold) {
            conversationSpeech.recordingDetectedSpeech = true;
            conversationSpeech.recordingLastVoiceAt = now;
        }

        const speechHasEnded =
            conversationSpeech.recordingDetectedSpeech &&
            now - conversationSpeech.recordingLastVoiceAt >= conversationSpeech.silenceDelayMs;
        const reachedHardStop = now - conversationSpeech.recordingStartedAt >= hardStopMs;

        if (speechHasEnded || reachedHardStop) {
            try {
                conversationSpeech.mediaRecorder.stop();
            } catch (error) {
                console.debug('[conversationSpeech] Failed to stop recorder after silence detection', error);
            }
            return;
        }

        conversationSpeech.recorderMonitorFrame = window.requestAnimationFrame(tick);
    };

    conversationSpeech.recorderMonitorFrame = window.requestAnimationFrame(tick);
}

async function startConversationRecorderTranscription(language) {
    if (!supportsConversationRecorderFallback()) {
        return false;
    }

    const resolvedLanguage = toSpeechLang(language);
    if (resolvedLanguage) {
        conversationSpeech.language = resolvedLanguage;
    }

    if (conversationSpeech.isListening || conversationSpeech.isStarting) {
        return true;
    }

    conversationSpeech.manualStop = false;
    conversationSpeech.isStarting = true;
    conversationSpeech.recordingChunks = [];
    conversationSpeech.recordingDetectedSpeech = false;
    conversationSpeech.recordingStartedAt = 0;
    conversationSpeech.recordingLastVoiceAt = 0;

    try {
        const stream = await navigator.mediaDevices.getUserMedia({
            audio: {
                echoCancellation: true,
                noiseSuppression: true,
                autoGainControl: true
            }
        });

        conversationSpeech.recordingStream = stream;
        conversationSpeech.permissionState = 'granted';
        conversationSpeech.recordingMimeType = selectConversationRecorderMimeType();

        const recorder = conversationSpeech.recordingMimeType
            ? new MediaRecorder(stream, { mimeType: conversationSpeech.recordingMimeType })
            : new MediaRecorder(stream);

        recorder.onstart = () => {
            conversationSpeech.isStarting = false;
            conversationSpeech.isListening = true;
            conversationSpeech.recordingStartedAt = performance.now();
            conversationSpeech.recordingLastVoiceAt = conversationSpeech.recordingStartedAt;
            resetConversationTranscriptBuffers();
            clearConversationSilenceTimer();
            clearConversationListenWatchdog();
            invokeConversationCallback('OnSpeechRecognitionStarted');

            try {
                const AudioContextCtor = window.AudioContext || window.webkitAudioContext;
                if (AudioContextCtor) {
                    const context = new AudioContextCtor();
                    const source = context.createMediaStreamSource(stream);
                    const analyser = context.createAnalyser();
                    analyser.fftSize = 2048;
                    analyser.smoothingTimeConstant = 0.82;
                    source.connect(analyser);
                    conversationSpeech.recorderMonitorContext = context;
                    conversationSpeech.recorderMonitorSource = source;
                    conversationSpeech.recorderMonitorAnalyser = analyser;
                    monitorConversationRecorderInput();
                }
            } catch (error) {
                console.debug('[conversationSpeech] Failed to start recorder audio monitor', error);
            }
        };

        recorder.ondataavailable = event => {
            if (event.data && event.data.size > 0) {
                conversationSpeech.recordingChunks.push(event.data);
            }
        };

        recorder.onerror = async event => {
            const errorCode = event?.error?.name || event?.name || 'audio-capture';
            cleanupConversationRecorderState();
            conversationSpeech.isStarting = false;
            conversationSpeech.isListening = false;
            await invokeConversationCallback('OnSpeechRecognitionError', errorCode);
            await invokeConversationCallback('OnSpeechRecognitionEnded', true);
        };

        recorder.onstop = async () => {
            const wasManualStop = conversationSpeech.manualStop;
            const recordedSpeech = conversationSpeech.recordingDetectedSpeech;
            const audioChunks = [...conversationSpeech.recordingChunks];
            const mimeType = conversationSpeech.recordingMimeType || recorder.mimeType || 'audio/webm';

            cleanupConversationRecorderState();
            conversationSpeech.manualStop = false;
            conversationSpeech.isStarting = false;
            conversationSpeech.isListening = false;

            if (wasManualStop) {
                await invokeConversationCallback('OnSpeechRecognitionEnded', true);
                return;
            }

            const recordingDurationMs = Math.max(0, performance.now() - conversationSpeech.recordingStartedAt);
            const shouldAttemptUpload =
                audioChunks.length > 0 &&
                (recordedSpeech || recordingDurationMs >= 900);

            if (!shouldAttemptUpload) {
                await invokeConversationCallback('OnSpeechRecognitionError', 'no-speech');
                await invokeConversationCallback('OnSpeechRecognitionEnded', true);
                return;
            }

            try {
                await invokeConversationCallback('OnSpeechRecognitionProcessing');
                const blob = new Blob(audioChunks, { type: mimeType });
                const transcript = await uploadConversationRecordingForTranscription(blob);

                if (!transcript) {
                    await invokeConversationCallback('OnSpeechRecognitionError', 'transcription-empty');
                    await invokeConversationCallback('OnSpeechRecognitionEnded', true);
                    return;
                }

                await invokeConversationCallback('OnSpeechRecognitionFinal', transcript);
                await invokeConversationCallback('OnSpeechRecognitionEnded', false);
            } catch (error) {
                console.warn('[conversationSpeech] Recorder transcription failed', error);
                await invokeConversationCallback('OnSpeechRecognitionError', 'transcription-failed');
                await invokeConversationCallback('OnSpeechRecognitionEnded', true);
            }
        };

        conversationSpeech.mediaRecorder = recorder;
        recorder.start(220);
        return true;
    } catch (error) {
        const errorName = error && error.name ? error.name : '';
        conversationSpeech.isStarting = false;
        conversationSpeech.isListening = false;
        cleanupConversationRecorderState();

        if (errorName === 'NotAllowedError' || errorName === 'PermissionDeniedError') {
            conversationSpeech.permissionState = 'denied';
            await invokeConversationCallback('OnSpeechRecognitionError', 'not-allowed');
            return false;
        }

        if (errorName === 'NotFoundError' || errorName === 'DevicesNotFoundError') {
            conversationSpeech.permissionState = 'unavailable';
            await invokeConversationCallback('OnSpeechRecognitionError', 'audio-capture');
            return false;
        }

        await invokeConversationCallback('OnSpeechRecognitionError', 'audio-capture');
        return false;
    }
}

async function recoverConversationListeningFromStall() {
    const environment = conversationSpeech.environment || getConversationEnvironment();
    if (!environment.isMobileSafari ||
        conversationSpeech.useRecorderFallback ||
        conversationSpeech.manualStop ||
        conversationSpeech.recoveringFromAudioCapture ||
        !conversationSpeech.recognition) {
        return;
    }

    conversationSpeech.recoveringFromAudioCapture = true;
    conversationSpeech.isListening = false;
    conversationSpeech.isStarting = false;
    clearConversationSilenceTimer();
    clearConversationListenWatchdog();

    await invokeConversationCallback('OnSpeechRecognitionError', 'ios-stalled');

    try {
        conversationSpeech.recognition.onstart = null;
        conversationSpeech.recognition.onresult = null;
        conversationSpeech.recognition.onerror = null;
        conversationSpeech.recognition.onend = null;
        conversationSpeech.recognition.stop();
    } catch (error) {
        console.debug('[conversationSpeech] Failed to stop stalled recognition', error);
    }

    conversationSpeech.recognition = null;
    resetConversationTranscriptBuffers();
    await warmConversationMicrophone();
    await delay(380);
    conversationSpeech.recoveringFromAudioCapture = false;
    await startConversationSpeechRecognition(conversationSpeech.language, true);
}

function scheduleConversationListenWatchdog() {
    clearConversationListenWatchdog();

    const environment = conversationSpeech.environment || getConversationEnvironment();
    if (!environment.isMobileSafari) {
        return;
    }

    conversationSpeech.listenWatchdogTimer = window.setTimeout(() => {
        const hasTranscript = !!conversationSpeech.finalTranscript || !!conversationSpeech.interimTranscript;

        if (!conversationSpeech.isListening ||
            conversationSpeech.manualStop ||
            conversationSpeech.recoveringFromAudioCapture ||
            hasTranscript) {
            return;
        }

        void recoverConversationListeningFromStall();
    }, 5800);
}

async function warmConversationMicrophone() {
    if (!navigator.mediaDevices || !navigator.mediaDevices.getUserMedia) {
        conversationSpeech.permissionState = 'unsupported';
        return conversationSpeech.permissionState;
    }

    if (conversationSpeech.warmStream) {
        const activeTracks = conversationSpeech.warmStream.getAudioTracks().filter(track => track.readyState === 'live');
        if (activeTracks.length > 0) {
            conversationSpeech.permissionState = 'granted';
            return conversationSpeech.permissionState;
        }

        stopWarmConversationMicrophone();
    }

    try {
        const stream = await navigator.mediaDevices.getUserMedia({
            audio: {
                echoCancellation: true,
                noiseSuppression: true,
                autoGainControl: true
            }
        });

        const environment = conversationSpeech.environment || getConversationEnvironment();
        conversationSpeech.environment = environment;

        if (environment.isMobileSafari) {
            conversationSpeech.warmStream = stream;
            await releaseConversationMicrophoneForRecognition();
        } else {
            await delay(120);
            stream.getTracks().forEach(track => track.stop());
        }

        conversationSpeech.permissionState = 'granted';
        return conversationSpeech.permissionState;
    } catch (error) {
        const errorName = error && error.name ? error.name : '';

        if (errorName === 'NotAllowedError' || errorName === 'PermissionDeniedError') {
            conversationSpeech.permissionState = 'denied';
        } else if (errorName === 'NotFoundError' || errorName === 'DevicesNotFoundError') {
            conversationSpeech.permissionState = 'unavailable';
        } else {
            conversationSpeech.permissionState = 'error';
        }

        console.warn('[conversationSpeech] Microphone warm-up failed', error);
        return conversationSpeech.permissionState;
    }
}

function scheduleConversationAutoStop() {
    clearConversationSilenceTimer();

    conversationSpeech.silenceTimer = window.setTimeout(() => {
        if (!conversationSpeech.recognition ||
            (!conversationSpeech.isListening && !conversationSpeech.isStarting)) {
            return;
        }

        try {
            conversationSpeech.recognition.stop();
        } catch (error) {
            console.debug('[conversationSpeech] auto-stop failed', error);
        }
    }, conversationSpeech.silenceDelayMs);
}

function ensureConversationRecognition(forceNew = false) {
    if (forceNew) {
        resetConversationRecognition();
    }

    if (conversationSpeech.recognition) {
        return conversationSpeech.recognition;
    }

    const SpeechRecognitionCtor = getSpeechRecognitionCtor();
    if (!SpeechRecognitionCtor) {
        return null;
    }

    const recognitionOptions = getConversationRecognitionOptions();
    const recognition = new SpeechRecognitionCtor();
    recognition.continuous = recognitionOptions.continuous;
    recognition.interimResults = recognitionOptions.interimResults;
    recognition.maxAlternatives = 1;
    recognition.lang = conversationSpeech.language;

    recognition.onstart = () => {
        conversationSpeech.isStarting = false;
        conversationSpeech.isListening = true;
        conversationSpeech.recoveryAttempts = 0;
        conversationSpeech.recoveringFromAudioCapture = false;
        resetConversationTranscriptBuffers();
        clearConversationSilenceTimer();
        clearConversationListenWatchdog();
        scheduleConversationListenWatchdog();
        invokeConversationCallback('OnSpeechRecognitionStarted');
    };

    recognition.onresult = event => {
        let interimTranscript = '';
        let finalTranscript = '';

        for (let i = 0; i < event.results.length; i++) {
            const transcript = (event.results[i][0] && event.results[i][0].transcript || '').trim();
            if (!transcript) {
                continue;
            }

            if (event.results[i].isFinal) {
                finalTranscript += (finalTranscript ? ' ' : '') + transcript;
            } else {
                interimTranscript += (interimTranscript ? ' ' : '') + transcript;
            }
        }

        conversationSpeech.finalTranscript = finalTranscript.trim();
        conversationSpeech.interimTranscript = interimTranscript.trim();

        const combinedTranscript = [
            conversationSpeech.finalTranscript,
            conversationSpeech.interimTranscript
        ].filter(Boolean).join(' ').trim();

        if (combinedTranscript) {
            clearConversationListenWatchdog();
            invokeConversationCallback('OnSpeechRecognitionInterim', combinedTranscript);
            scheduleConversationAutoStop();
        }
    };

    recognition.onerror = async event => {
        conversationSpeech.isStarting = false;
        clearConversationSilenceTimer();
        clearConversationListenWatchdog();

        if (event && event.error === 'aborted' && conversationSpeech.manualStop) {
            return;
        }

        const errorCode = event && event.error ? event.error : 'unknown';
        const environment = conversationSpeech.environment || getConversationEnvironment();
        const shouldRecover =
            errorCode === 'audio-capture' &&
            !conversationSpeech.manualStop &&
            environment.isMobileSafari &&
            conversationSpeech.recoveryAttempts < conversationSpeech.maxRecoveryAttempts;

        if (shouldRecover) {
            conversationSpeech.recoveryAttempts += 1;
            conversationSpeech.recoveringFromAudioCapture = true;
            resetConversationRecognition();
            await warmConversationMicrophone();
            await delay(420);
            await startConversationSpeechRecognition(conversationSpeech.language, true);
            return;
        }

        invokeConversationCallback('OnSpeechRecognitionError', errorCode);
    };

    recognition.onend = async () => {
        const wasManualStop = conversationSpeech.manualStop;
        const wasRecovering = conversationSpeech.recoveringFromAudioCapture;
        const finalTranscript = [
            conversationSpeech.finalTranscript,
            conversationSpeech.interimTranscript
        ].filter(Boolean).join(' ').trim();

        clearConversationSilenceTimer();
        clearConversationListenWatchdog();
        conversationSpeech.manualStop = false;
        conversationSpeech.isStarting = false;
        conversationSpeech.isListening = false;
        conversationSpeech.recognition = null;

        if (wasRecovering) {
            conversationSpeech.recoveringFromAudioCapture = false;
            resetConversationTranscriptBuffers();
            return;
        }

        if (!wasManualStop && finalTranscript) {
            await invokeConversationCallback('OnSpeechRecognitionFinal', finalTranscript);
        }

        resetConversationTranscriptBuffers();
        await invokeConversationCallback('OnSpeechRecognitionEnded', wasManualStop);
    };

    conversationSpeech.recognition = recognition;
    return recognition;
}

export function isSpeechRecognitionSupported() {
    return !!getSpeechRecognitionCtor() || supportsConversationRecorderFallback();
}

export function configureConversationSpeech(dotNetRef, language, silenceDelayMs) {
    conversationSpeech.dotNetRef = dotNetRef || conversationSpeech.dotNetRef;
    conversationSpeech.environment = getConversationEnvironment();
    conversationSpeech.useRecorderFallback =
        conversationSpeech.environment.isMobileSafari &&
        supportsConversationRecorderFallback();
    conversationSpeech.maxRecoveryAttempts = conversationSpeech.environment.isMobileSafari ? 2 : 1;

    const resolvedLanguage = toSpeechLang(language);
    if (resolvedLanguage) {
        conversationSpeech.language = resolvedLanguage;
    }

    if (typeof silenceDelayMs === 'number' && silenceDelayMs > 0) {
        conversationSpeech.silenceDelayMs = silenceDelayMs;
    }

    if (conversationSpeech.useRecorderFallback) {
        return true;
    }

    const recognition = ensureConversationRecognition(conversationSpeech.environment.isMobileSafari);
    if (recognition) {
        recognition.lang = conversationSpeech.language;
    }

    return !!recognition;
}

export function getConversationSpeechCapabilities() {
    const supportsMicrophoneAccess = !!(navigator.mediaDevices && navigator.mediaDevices.getUserMedia);
    const supportsSpeechRecognition = !!getSpeechRecognitionCtor();
    const supportsRecorderFallback = supportsConversationRecorderFallback();

    return {
        isSecureContext: !!window.isSecureContext,
        supportsMicrophoneAccess,
        supportsSpeechRecognition: supportsSpeechRecognition || supportsRecorderFallback,
        permissionState: supportsMicrophoneAccess
            ? (conversationSpeech.permissionState || 'unknown')
            : 'unsupported'
    };
}

export async function getConversationMicrophonePermissionState() {
    if (!navigator.mediaDevices || !navigator.mediaDevices.getUserMedia) {
        conversationSpeech.permissionState = 'unsupported';
        return conversationSpeech.permissionState;
    }

    if (!navigator.permissions || !navigator.permissions.query) {
        return conversationSpeech.permissionState || 'unknown';
    }

    try {
        const permission = await navigator.permissions.query({ name: 'microphone' });
        conversationSpeech.permissionState = permission.state || 'unknown';
        return conversationSpeech.permissionState;
    } catch (error) {
        console.debug('[conversationSpeech] Could not query microphone permission state', error);
        return conversationSpeech.permissionState || 'unknown';
    }
}

export async function requestConversationMicrophoneAccess() {
    return warmConversationMicrophone();
}

export async function startConversationSpeechRecognition(language, forceFreshRecognition = false) {
    const environment = conversationSpeech.environment || getConversationEnvironment();
    conversationSpeech.environment = environment;
    conversationSpeech.useRecorderFallback =
        environment.isMobileSafari &&
        supportsConversationRecorderFallback();
    const recognitionOptions = getConversationRecognitionOptions();

    if (conversationSpeech.useRecorderFallback) {
        return startConversationRecorderTranscription(language);
    }

    const recognition = ensureConversationRecognition(forceFreshRecognition || environment.isMobileSafari);
    if (!recognition) {
        return false;
    }

    const resolvedLanguage = toSpeechLang(language);
    if (resolvedLanguage) {
        conversationSpeech.language = resolvedLanguage;
        recognition.lang = resolvedLanguage;
    }

    if (conversationSpeech.isListening || conversationSpeech.isStarting) {
        return true;
    }

    if (environment.isMobileSafari) {
        const permissionState = await warmConversationMicrophone();
        if (permissionState !== 'granted') {
            return false;
        }
    }

    if (recognitionOptions.startDelayMs > 0) {
        await delay(recognitionOptions.startDelayMs);
    }

    conversationSpeech.manualStop = false;
    conversationSpeech.isStarting = true;
    conversationSpeech.recoveringFromAudioCapture = false;

    try {
        recognition.start();
        return true;
    } catch (error) {
        conversationSpeech.isStarting = false;
        console.error('[conversationSpeech] Failed to start recognition', error);

        if (!forceFreshRecognition && environment.isMobileSafari) {
            resetConversationRecognition();
            await delay(420);
            return startConversationSpeechRecognition(language, true);
        }

        return false;
    }
}

export function stopConversationSpeechRecognition(preserveWarmStream = false) {
    conversationSpeech.manualStop = true;
    conversationSpeech.isStarting = false;
    conversationSpeech.recoveringFromAudioCapture = false;
    clearConversationSilenceTimer();
    clearConversationListenWatchdog();

    if (conversationSpeech.mediaRecorder) {
        clearConversationRecorderMonitor();

        try {
            if (conversationSpeech.mediaRecorder.state !== 'inactive') {
                conversationSpeech.mediaRecorder.stop();
            }
        } catch (error) {
            console.debug('[conversationSpeech] recorder stop() failed', error);
        }

        if (!preserveWarmStream) {
            stopConversationRecordingStream();
        }

        return;
    }

    if (!preserveWarmStream) {
        stopWarmConversationMicrophone();
    }

    if (!conversationSpeech.recognition) {
        return;
    }

    try {
        conversationSpeech.recognition.stop();
    } catch (error) {
        console.debug('[conversationSpeech] stop() failed', error);
    }
}

export function speakText(text, language) {
    if (!('speechSynthesis' in window) || !text) {
        return false;
    }

    window.speechSynthesis.cancel();

    const utterance = new SpeechSynthesisUtterance(text);
    const lang = toSpeechLang(language);
    if (lang) {
        utterance.lang = lang;
    }

    window.speechSynthesis.speak(utterance);
    return true;
}

export function speakConversationText(text, language, dotNetRef) {
    if (!('speechSynthesis' in window) || !text) {
        return false;
    }

    conversationSpeech.dotNetRef = dotNetRef || conversationSpeech.dotNetRef;

    window.speechSynthesis.cancel();

    const utterance = new SpeechSynthesisUtterance(text);
    const lang = toSpeechLang(language);
    if (lang) {
        utterance.lang = lang;
    }

    utterance.onboundary = event => {
        if (typeof event.charIndex === 'number') {
            invokeConversationCallback('OnBrowserSpeechBoundary', event.charIndex);
        }
    };

    utterance.onerror = event => {
        invokeConversationCallback(
            'OnBrowserSpeechFailed',
            event && event.error ? event.error : 'speech-synthesis-error');
    };

    utterance.onend = () => {
        invokeConversationCallback('OnJsPlaybackEnded');
    };

    window.speechSynthesis.speak(utterance);
    return true;
}

export function stopSpeech() {
    if ('speechSynthesis' in window) {
        window.speechSynthesis.cancel();
    }
}

