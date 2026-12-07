using System.Runtime.InteropServices;
using HAICtor.Core.Speech;

namespace HAICtor.Audio;

/// <summary>
/// Reconnaissance locale par Vosk (libvosk.dll téléchargée avec son modèle), limitée par une grammaire aux mots du réveil.
/// Le modèle charge en environ une seconde : à créer hors du fil de l'interface.
/// </summary>
internal sealed class VoskRecognizer : IDisposable
{
    private static readonly object LoadLock = new();
    private static Api? _api;

    private readonly Api _calls;
    private IntPtr _model;
    private IntPtr _recognizer;

    private VoskRecognizer(Api calls, IntPtr model, IntPtr recognizer)
    {
        _calls = calls;
        _model = model;
        _recognizer = recognizer;
    }

    /// <summary>Reconnaissance du mot clé dans la langue du modèle ; null si Vosk ou le modèle manque.</summary>
    public static VoskRecognizer? Create(SpeechFiles files, bool french, string keyword)
    {
        if (!files.HasVosk(french))
            return null;
        var calls = Load(files);
        var model = calls.ModelNew(files.VoskModel(french));
        if (model == IntPtr.Zero)
            return null;
        var recognizer = calls.RecognizerNewGrammar(model, Microphone.SampleRate, WakeWords.Grammar(keyword, french));
        if (recognizer == IntPtr.Zero)
        {
            calls.ModelFree(model);
            return null;
        }
        calls.RecognizerSetWords(recognizer, 1);
        return new VoskRecognizer(calls, model, recognizer);
    }

    /// <summary>Mots du mot clé que le modèle ne connaît pas ; vide si Vosk ou le modèle n'est pas encore téléchargé.</summary>
    public static IReadOnlyList<string> UnknownWords(SpeechFiles files, bool french, string keyword)
    {
        if (!files.HasVosk(french))
            return [];
        var calls = Load(files);
        var model = calls.ModelNew(files.VoskModel(french));
        if (model == IntPtr.Zero)
            return [];
        try
        {
            return [.. WakeWords.Words(keyword).Where(word => calls.ModelFindWord(model, word) < 0)];
        }
        finally
        {
            calls.ModelFree(model);
        }
    }

    /// <summary>Son reçu ; résultat final (JSON) quand une phrase se termine, sinon null.</summary>
    public string? Accept(byte[] block)
    {
        if (_calls.AcceptWaveform(_recognizer, block, block.Length) == 0)
            return null;
        return Marshal.PtrToStringUTF8(_calls.Result(_recognizer));
    }

    public void Dispose()
    {
        if (_recognizer != IntPtr.Zero)
            _calls.RecognizerFree(_recognizer);
        if (_model != IntPtr.Zero)
            _calls.ModelFree(_model);
        _recognizer = _model = IntPtr.Zero;
    }

    private static Api Load(SpeechFiles files)
    {
        lock (LoadLock)
        {
            if (_api is null)
            {
                _api = new Api(NativeLibrary.Load(files.VoskLibrary));
                _api.SetLogLevel(-1);
            }
            return _api;
        }
    }

    /// <summary>Fonctions de libvosk.dll, lues dans la bibliothèque chargée depuis le dossier des fichiers vocaux.</summary>
    private sealed class Api(IntPtr library)
    {
        public readonly SetLogLevelFn SetLogLevel = Get<SetLogLevelFn>(library, "vosk_set_log_level");
        public readonly ModelNewFn ModelNew = Get<ModelNewFn>(library, "vosk_model_new");
        public readonly FreeFn ModelFree = Get<FreeFn>(library, "vosk_model_free");
        public readonly ModelFindWordFn ModelFindWord = Get<ModelFindWordFn>(library, "vosk_model_find_word");
        public readonly RecognizerNewGrammarFn RecognizerNewGrammar = Get<RecognizerNewGrammarFn>(library, "vosk_recognizer_new_grm");
        public readonly SetWordsFn RecognizerSetWords = Get<SetWordsFn>(library, "vosk_recognizer_set_words");
        public readonly AcceptWaveformFn AcceptWaveform = Get<AcceptWaveformFn>(library, "vosk_recognizer_accept_waveform");
        public readonly ResultFn Result = Get<ResultFn>(library, "vosk_recognizer_result");
        public readonly FreeFn RecognizerFree = Get<FreeFn>(library, "vosk_recognizer_free");

        private static T Get<T>(IntPtr library, string name) where T : Delegate =>
            Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(library, name));
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void SetLogLevelFn(int level);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr ModelNewFn([MarshalAs(UnmanagedType.LPUTF8Str)] string path);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void FreeFn(IntPtr handle);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int ModelFindWordFn(IntPtr model, [MarshalAs(UnmanagedType.LPUTF8Str)] string word);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr RecognizerNewGrammarFn(IntPtr model, float sampleRate, [MarshalAs(UnmanagedType.LPUTF8Str)] string grammar);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void SetWordsFn(IntPtr recognizer, int words);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int AcceptWaveformFn(IntPtr recognizer, byte[] data, int length);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr ResultFn(IntPtr recognizer);
}
