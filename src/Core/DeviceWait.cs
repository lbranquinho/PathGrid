using System;
using System.Threading;

namespace PathGrid.Core
{
    // A espera de um trabalho por um dispositivo que saiu do ar: a ação que falhou é repetida quando ele volta.
    sealed class DeviceWait
    {
        readonly ILocation _source, _dest;   // _dest é null num trabalho que só exclui
        readonly Action<bool> _waiting;      // avisa o trabalho quando a espera começa (true) e termina (false)
        readonly object _sync = new object();
        bool _checking;    // uma thread está consultando, ou esperando, os dispositivos
        int _outages;      // quedas de dispositivo já esperadas até o fim

        public DeviceWait(ILocation source, ILocation dest, Action<bool> waiting)
        {
            _source = source;
            _dest = dest;
            _waiting = waiting;
        }

        // Roda action. Se ela falhar com a origem ou o destino fora do ar, espera o dispositivo voltar e roda de novo.
        // Devolve null quando deu certo, ou a falha que não vem de dispositivo ausente. O cancelamento passa direto.
        // destPath pode ser null quando a ação só toca a origem.
        public Exception Attempt(string sourcePath, string destPath, Action action, CancellationToken ct)
        {
            for (;;)
            {
                ct.ThrowIfCancellationRequested();
                int outages;
                lock (_sync) outages = _outages;
                try
                {
                    action();
                    return null;
                }
                catch (Exception ex)
                {
                    if (ex is OperationCanceledException && ct.IsCancellationRequested) throw;
                    if (!WaitForDevices(sourcePath, destPath, outages, ct)) return ex;
                }
            }
        }

        // Chamado depois de uma falha. Devolve true quando ela coincidiu com um dispositivo fora do ar que já voltou
        // (é para tentar de novo) e false quando os dois lados estão no ar (a falha é do item).
        bool WaitForDevices(string sourcePath, string destPath, int outagesBefore, CancellationToken ct)
        {
            lock (_sync)
            {
                // Uma thread por vez consulta os dispositivos, porque IsOnline pode demorar muito numa pasta de rede que
                // caiu; as outras esperam o resultado dela.
                while (_checking) Monitor.Wait(_sync);
                if (_outages != outagesBefore) return true;   // outra thread já esperou a queda que derrubou esta tentativa
                _checking = true;
            }
            bool waited = false;
            try
            {
                ct.ThrowIfCancellationRequested();
                if (Online(sourcePath, destPath)) return false;
                waited = true;
                _waiting(true);
                do
                {
                    ct.WaitHandle.WaitOne(Tuning.DevicePollMs);
                    ct.ThrowIfCancellationRequested();
                }
                while (!Online(sourcePath, destPath));
                return true;
            }
            finally
            {
                // O trabalho volta a Running antes de as outras threads tentarem de novo.
                if (waited) _waiting(false);
                lock (_sync)
                {
                    _checking = false;
                    if (waited) _outages++;
                    Monitor.PulseAll(_sync);
                }
            }
        }

        bool Online(string sourcePath, string destPath)
        {
            if (!_source.IsOnline(sourcePath)) return false;
            return _dest == null || destPath == null || _dest.IsOnline(destPath);
        }
    }
}
