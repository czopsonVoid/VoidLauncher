using System.Diagnostics;

// Zapisuje adresy, pod którymi pobieranie się nie udało (także z bibliotek)
sealed class HttpLog : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>
{
    readonly Action<string> write;
    HttpLog(Action<string> write) => this.write = write;
    public static void Start(Action<string> write) => DiagnosticListener.AllListeners.Subscribe(new HttpLog(write));

    public void OnNext(DiagnosticListener listener)
    {
        if (listener.Name == "HttpHandlerDiagnosticListener") listener.Subscribe(this);
    }

    public void OnNext(KeyValuePair<string, object?> e)
    {
        if (!e.Key.EndsWith("Stop") && !e.Key.EndsWith("Response")) return;
        if (e.Value?.GetType().GetProperty("Response")?.GetValue(e.Value) is HttpResponseMessage r && (int)r.StatusCode >= 400)
            write($"BŁĄD {(int)r.StatusCode}: {r.RequestMessage?.RequestUri}");
    }

    public void OnCompleted() { }
    public void OnError(Exception error) { }
}
