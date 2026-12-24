using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;

namespace ChineseView.Services;

public sealed record SpeechResult(bool Success, string Message)
{
    public static SpeechResult Succeeded() =>
        new(true, string.Empty);

    public static SpeechResult Failed(string message) =>
        new(false, message);
}

/// <summary>
/// Pronuncia texto chino mediante una voz SAPI instalada en Windows.
/// Todas las llamadas COM se ejecutan en un hilo STA propio para no bloquear
/// la interfaz ni depender del hilo desde el que se solicita la pronunciación.
/// </summary>
public sealed class SpeechService : IDisposable
{
    private const int SpeakAsynchronously = 1;
    private const int PurgeBeforeSpeaking = 2;
    private const int SpeakAndPurge = SpeakAsynchronously | PurgeBeforeSpeaking;
    private static readonly TimeSpan StartupVoiceProbeTimeout =
        TimeSpan.FromMilliseconds(750);

    private static readonly int[] PreferredChineseLocales =
    [
        0x0804, // zh-CN
        0x0404, // zh-TW
        0x0C04, // zh-HK
        0x1004, // zh-SG
        0x1404  // zh-MO
    ];

    private readonly BlockingCollection<SpeechCommand> _commands = new();
    private readonly TaskCompletionSource<SpeechInitialization> _initialization =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Thread _workerThread;
    private readonly object _stateLock = new();

    private SpeechInitialization _state = SpeechInitialization.Pending;
    private string? _automaticVoiceName;
    private int _disposeStarted;

    public SpeechService()
    {
        _workerThread = new Thread(WorkerLoop)
        {
            IsBackground = true,
            Name = "ChineseView Speech"
        };
        _workerThread.SetApartmentState(ApartmentState.STA);
        _workerThread.Start();

        // Normal providers answer almost immediately. A slow or defective SAPI
        // provider must not hold the entire application startup for seconds;
        // the worker can still publish its final state after this brief probe.
        if (_initialization.Task.Wait(StartupVoiceProbeTimeout))
        {
            SetState(_initialization.Task.GetAwaiter().GetResult());
        }
        else
        {
            SetState(new SpeechInitialization(
                false,
                null,
                UiText.Get("error.speech.timeout"),
                []));
        }
    }

    /// <summary>Indica si hay una voz china local lista para utilizarse.</summary>
    public bool IsAvailable
    {
        get
        {
            lock (_stateLock)
            {
                return _state.IsAvailable;
            }
        }
    }

    /// <summary>Nombre de la voz china seleccionada, o <see langword="null"/>.</summary>
    public string? VoiceName
    {
        get
        {
            lock (_stateLock)
            {
                return _state.VoiceName;
            }
        }
    }

    public IReadOnlyList<string> AvailableVoices
    {
        get
        {
            lock (_stateLock)
            {
                return _state.AvailableVoices;
            }
        }
    }

    /// <summary>Motivo por el que la pronunciación no está disponible.</summary>
    public string? UnavailableReason
    {
        get
        {
            lock (_stateLock)
            {
                return _state.ErrorMessage;
            }
        }
    }

    /// <summary>
    /// Inicia la pronunciación sin bloquear el hilo llamador. Una solicitud
    /// nueva sustituye cualquier pronunciación que todavía esté reproduciéndose.
    /// </summary>
    public Task<SpeechResult> SpeakAsync(
        string text,
        int rate = 0,
        string? voiceName = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return Task.FromResult(SpeechResult.Failed(UiText.Get("error.speech.text")));
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<SpeechResult>(cancellationToken);
        }

        if (!IsAvailable)
        {
            return Task.FromResult(SpeechResult.Failed(
                UnavailableReason ?? UiText.Get("error.speech.noVoice")));
        }

        var completion = new TaskCompletionSource<SpeechResult>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var command = new SpeakCommand(
            text.Trim(),
            Math.Clamp(rate, -10, 10),
            string.IsNullOrWhiteSpace(voiceName) ? null : voiceName.Trim(),
            cancellationToken,
            completion);

        if (!TryEnqueue(command))
        {
            completion.TrySetResult(SpeechResult.Failed(
                UiText.Get("error.speech.closed")));
        }

        return completion.Task;
    }

    /// <summary>Looks for the voices again: one may have been installed since the start.</summary>
    public async Task<IReadOnlyList<string>> RefreshAsync()
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (TryEnqueue(new RefreshCommand(completion))) await completion.Task;
        return AvailableVoices;
    }

    /// <summary>Solicita detener la pronunciación actual.</summary>
    public void Stop()
    {
        _ = StopAsync();
    }

    /// <summary>Detiene la pronunciación sin bloquear el hilo llamador.</summary>
    public Task<SpeechResult> StopAsync()
    {
        var completion = new TaskCompletionSource<SpeechResult>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        if (!TryEnqueue(new StopCommand(completion)))
        {
            completion.TrySetResult(SpeechResult.Failed(
                UiText.Get("error.speech.closed")));
        }

        return completion.Task;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposeStarted, 1) != 0)
        {
            return;
        }

        try
        {
            _commands.Add(ShutdownCommand.Instance);
            _commands.CompleteAdding();
        }
        catch (ObjectDisposedException)
        {
            // Otro cierre terminó de liberar la cola.
        }
        catch (InvalidOperationException)
        {
            // El hilo ya completó la cola.
        }

        var workerStopped = Thread.CurrentThread == _workerThread;
        if (!workerStopped)
        {
            workerStopped = _workerThread.Join(TimeSpan.FromSeconds(2));
        }

        // A defective SAPI provider can remain inside a COM call. In that case
        // the background thread still needs its queue while it unwinds.
        if (workerStopped)
        {
            _commands.Dispose();
        }

        GC.SuppressFinalize(this);
    }

    private bool TryEnqueue(SpeechCommand command)
    {
        if (Volatile.Read(ref _disposeStarted) != 0)
        {
            return false;
        }

        try
        {
            _commands.Add(command);
            return true;
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private void WorkerLoop()
    {
        object? voice = null;

        try
        {
            var initialization = InitializeVoice(out voice);
            _automaticVoiceName = initialization.VoiceName;
            SetState(initialization);
            _initialization.TrySetResult(initialization);

            foreach (var command in _commands.GetConsumingEnumerable())
            {
                switch (command)
                {
                    case SpeakCommand speak:
                        ExecuteSpeak(voice, speak);
                        break;

                    case StopCommand stop:
                        ExecuteStop(voice, stop.Completion);
                        break;

                    case RefreshCommand refresh:
                        ReleaseComObject(voice);
                        initialization = InitializeVoice(out voice);
                        _automaticVoiceName = initialization.VoiceName;
                        SetState(initialization);
                        refresh.Completion.TrySetResult();
                        break;

                    case ShutdownCommand:
                        StopVoice(voice);
                        return;
                }
            }
        }
        catch (Exception exception)
        {
            var failure = new SpeechInitialization(
                false,
                null,
                UiText.Get("error.speech.start", FriendlyMessage(exception)),
                []);
            SetState(failure);
            _initialization.TrySetResult(failure);
            FailPendingCommands(failure.ErrorMessage!);
        }
        finally
        {
            ReleaseComObject(voice);
        }
    }

    private static SpeechInitialization InitializeVoice(out object? voice)
    {
        voice = null;

        try
        {
            var voiceType = Type.GetTypeFromProgID("SAPI.SpVoice", throwOnError: false);
            if (voiceType is null)
            {
                return new SpeechInitialization(
                    false,
                    null,
                    UiText.Get("error.speech.unavailable"),
                    []);
            }

            voice = Activator.CreateInstance(voiceType);
            if (voice is null)
            {
                return new SpeechInitialization(
                    false,
                    null,
                    UiText.Get("error.speech.unavailable"),
                    []);
            }

            var selection = SelectChineseVoice(voice);
            if (selection.Token is null)
            {
                return new SpeechInitialization(
                    false,
                    null,
                    UiText.Get("error.speech.noVoice"),
                    selection.Names);
            }

            try
            {
                SetProperty(voice, "Voice", selection.Token);
            }
            finally
            {
                ReleaseComObject(selection.Token);
            }

            return new SpeechInitialization(true, selection.Name, null, selection.Names);
        }
        catch (Exception exception)
        {
            ReleaseComObject(voice);
            voice = null;
            return new SpeechInitialization(
                false,
                null,
                UiText.Get("error.speech.start", FriendlyMessage(exception)),
                []);
        }
    }

    private static VoiceSelection SelectChineseVoice(object voice)
    {
        object? voices = null;
        object? bestToken = null;
        string? bestName = null;
        var bestScore = int.MaxValue;
        var names = new List<string>();

        try
        {
            voices = InvokeMethod(voice, "GetVoices", string.Empty, string.Empty);
            if (voices is null)
            {
                return VoiceSelection.None;
            }

            var countValue = GetProperty(voices, "Count");
            var count = Convert.ToInt32(countValue, CultureInfo.InvariantCulture);

            for (var index = 0; index < count; index++)
            {
                object? token = null;
                try
                {
                    token = InvokeMethod(voices, "Item", index);
                    if (token is null)
                    {
                        continue;
                    }

                    var name = Convert.ToString(
                        InvokeMethod(token, "GetDescription", 0),
                        CultureInfo.CurrentCulture) ?? UiText.Get("speech.defaultVoice");
                    var language = TryGetTokenAttribute(token, "Language");
                    var score = GetChineseVoiceScore(language, name);

                    if (score != int.MaxValue && !names.Contains(name, StringComparer.OrdinalIgnoreCase))
                    {
                        names.Add(name);
                    }

                    if (score >= bestScore)
                    {
                        continue;
                    }

                    ReleaseComObject(bestToken);
                    bestToken = token;
                    token = null;
                    bestName = name;
                    bestScore = score;
                }
                catch (COMException)
                {
                    // Una voz dañada no debe impedir probar las demás.
                }
                catch (TargetInvocationException)
                {
                    // Algunos proveedores SAPI no exponen todos los atributos.
                }
                finally
                {
                    ReleaseComObject(token);
                }
            }

            return bestScore == int.MaxValue
                ? new VoiceSelection(null, null, names)
                : new VoiceSelection(
                    bestToken,
                    bestName ?? UiText.Get("speech.defaultVoice"),
                    names);
        }
        finally
        {
            ReleaseComObject(voices);

            if (bestScore == int.MaxValue)
            {
                ReleaseComObject(bestToken);
            }
        }
    }

    private static int GetChineseVoiceScore(string? language, string voiceName)
    {
        if (!string.IsNullOrWhiteSpace(language))
        {
            var localeTokens = language.Split(
                [';', ',', ' '],
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            foreach (var localeToken in localeTokens)
            {
                var normalized = localeToken.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                    ? localeToken[2..]
                    : localeToken;

                if (!int.TryParse(
                        normalized,
                        NumberStyles.HexNumber,
                        CultureInfo.InvariantCulture,
                        out var locale))
                {
                    continue;
                }

                var preferredIndex = Array.IndexOf(PreferredChineseLocales, locale);
                if (preferredIndex >= 0)
                {
                    return preferredIndex;
                }

                // El identificador de idioma primario 0x04 corresponde al chino.
                if ((locale & 0x03FF) == 0x0004)
                {
                    return PreferredChineseLocales.Length;
                }
            }
        }

        return LooksLikeChineseVoiceName(voiceName)
            ? PreferredChineseLocales.Length + 1
            : int.MaxValue;
    }

    private static bool LooksLikeChineseVoiceName(string voiceName)
    {
        string[] indicators =
        [
            "Chinese",
            "Mandarin",
            "Cantonese",
            "中文",
            "汉语",
            "漢語",
            "普通话",
            "普通話",
            "国语",
            "國語",
            "粤语",
            "粵語"
        ];

        return indicators.Any(indicator =>
            voiceName.Contains(indicator, StringComparison.OrdinalIgnoreCase));
    }

    private static string? TryGetTokenAttribute(object token, string name)
    {
        try
        {
            return Convert.ToString(
                InvokeMethod(token, "GetAttribute", name),
                CultureInfo.InvariantCulture);
        }
        catch (COMException)
        {
            return null;
        }
        catch (TargetInvocationException)
        {
            return null;
        }
    }

    private void ExecuteSpeak(object? voice, SpeakCommand command)
    {
        if (command.CancellationToken.IsCancellationRequested)
        {
            command.Completion.TrySetCanceled(command.CancellationToken);
            return;
        }

        if (voice is null)
        {
            command.Completion.TrySetResult(SpeechResult.Failed(
                UnavailableReason ?? UiText.Get("error.speech.noVoice")));
            return;
        }

        try
        {
            var requestedVoiceName = command.VoiceName ?? _automaticVoiceName;
            if (requestedVoiceName is not null &&
                !string.Equals(
                    VoiceName,
                    requestedVoiceName,
                    StringComparison.OrdinalIgnoreCase))
            {
                if (!TryApplyVoice(voice, requestedVoiceName))
                {
                    command.Completion.TrySetResult(SpeechResult.Failed(
                        UiText.Get("error.speech.voiceGone", requestedVoiceName)));
                    return;
                }

                SetState(new SpeechInitialization(
                    true,
                    requestedVoiceName,
                    null,
                    AvailableVoices));
            }

            SetProperty(voice, "Rate", command.Rate);
            _ = InvokeMethod(voice, "Speak", command.Text, SpeakAndPurge);
            command.Completion.TrySetResult(SpeechResult.Succeeded());
        }
        catch (Exception exception)
        {
            command.Completion.TrySetResult(SpeechResult.Failed(
                UiText.Get("error.speech.speak", FriendlyMessage(exception))));
        }
    }

    private static bool TryApplyVoice(object voice, string requestedName)
    {
        object? voices = null;

        try
        {
            voices = InvokeMethod(voice, "GetVoices", string.Empty, string.Empty);
            if (voices is null)
            {
                return false;
            }

            var count = Convert.ToInt32(
                GetProperty(voices, "Count"),
                CultureInfo.InvariantCulture);

            for (var index = 0; index < count; index++)
            {
                object? token = null;
                try
                {
                    token = InvokeMethod(voices, "Item", index);
                    if (token is null)
                    {
                        continue;
                    }

                    var name = Convert.ToString(
                        InvokeMethod(token, "GetDescription", 0),
                        CultureInfo.CurrentCulture);
                    if (!string.Equals(name, requestedName, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    SetProperty(voice, "Voice", token);
                    return true;
                }
                finally
                {
                    ReleaseComObject(token);
                }
            }

            return false;
        }
        finally
        {
            ReleaseComObject(voices);
        }
    }

    private static void ExecuteStop(
        object? voice,
        TaskCompletionSource<SpeechResult> completion)
    {
        try
        {
            StopVoice(voice);
            completion.TrySetResult(SpeechResult.Succeeded());
        }
        catch (Exception exception)
        {
            completion.TrySetResult(SpeechResult.Failed(
                UiText.Get("error.speech.speak", FriendlyMessage(exception))));
        }
    }

    private static void StopVoice(object? voice)
    {
        if (voice is not null)
        {
            _ = InvokeMethod(voice, "Speak", string.Empty, SpeakAndPurge);
        }
    }

    private void FailPendingCommands(string message)
    {
        while (_commands.TryTake(out var command))
        {
            switch (command)
            {
                case SpeakCommand speak:
                    speak.Completion.TrySetResult(SpeechResult.Failed(message));
                    break;

                case StopCommand stop:
                    stop.Completion.TrySetResult(SpeechResult.Failed(message));
                    break;

                case RefreshCommand refresh:
                    refresh.Completion.TrySetResult();
                    break;
            }
        }
    }

    private void SetState(SpeechInitialization state)
    {
        lock (_stateLock)
        {
            _state = state;
        }
    }

    private static object? InvokeMethod(object target, string name, params object?[] arguments) =>
        target.GetType().InvokeMember(
            name,
            BindingFlags.InvokeMethod,
            binder: null,
            target,
            arguments,
            CultureInfo.InvariantCulture);

    private static object? GetProperty(object target, string name) =>
        target.GetType().InvokeMember(
            name,
            BindingFlags.GetProperty,
            binder: null,
            target,
            args: null,
            CultureInfo.InvariantCulture);

    private static void SetProperty(object target, string name, object value)
    {
        _ = target.GetType().InvokeMember(
            name,
            BindingFlags.SetProperty,
            binder: null,
            target,
            [value],
            CultureInfo.InvariantCulture);
    }

    private static string FriendlyMessage(Exception exception)
    {
        var actual = exception is TargetInvocationException { InnerException: not null }
            ? exception.InnerException
            : exception;
        return actual.Message;
    }

    private static void ReleaseComObject(object? value)
    {
        if (value is not null && Marshal.IsComObject(value))
        {
            try
            {
                _ = Marshal.FinalReleaseComObject(value);
            }
            catch (InvalidComObjectException)
            {
                // Ya fue liberado por otro proxy del mismo objeto COM.
            }
        }
    }

    private abstract record SpeechCommand;

    private sealed record SpeakCommand(
        string Text,
        int Rate,
        string? VoiceName,
        CancellationToken CancellationToken,
        TaskCompletionSource<SpeechResult> Completion) : SpeechCommand;

    private sealed record StopCommand(
        TaskCompletionSource<SpeechResult> Completion) : SpeechCommand;

    private sealed record RefreshCommand(TaskCompletionSource Completion) : SpeechCommand;

    private sealed record ShutdownCommand : SpeechCommand
    {
        public static ShutdownCommand Instance { get; } = new();
    }

    private sealed record SpeechInitialization(
        bool IsAvailable,
        string? VoiceName,
        string? ErrorMessage,
        IReadOnlyList<string> AvailableVoices)
    {
        public static SpeechInitialization Pending { get; } =
            new(false, null, UiText.Get("error.speech.pending"), []);
    }

    private sealed record VoiceSelection(
        object? Token,
        string? Name,
        IReadOnlyList<string> Names)
    {
        public static VoiceSelection None { get; } = new(null, null, []);
    }
}
