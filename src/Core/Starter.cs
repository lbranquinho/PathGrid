using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace PathGrid.Core
{
    // Lança trabalho por uma thread própria. No .NET Framework quem enfileira no pool cria a thread nova quando falta
    // uma, e criar thread chegou a levar 2 a 4 s com uma movida grande em andamento: com isto quem espera é a thread do
    // lançador, nunca a da interface. Pedir só enfileira e acorda. Os lançamentos de um Starter são em fila: um lançamento
    // lento atrasa os seguintes (a janela continua respondendo).
    // Se o lançamento falhar (sem memória para outra thread, por exemplo), o trabalho roda ali mesmo, na thread do
    // lançador: nunca some, e quem marcou um contador antes de pedir vê o fim dele.
    public sealed class Starter
    {
        public static readonly Starter Shared = new Starter(delegate(Action a) { Task.Run(a); }, 0, "pg-lançador");

        // Uma thread nova por pedido, com a pilha de Tuning.JobStackBytes, criada pela thread do lançador: para o que pode
        // apagar de vez uma pasta funda fora da fila (o desfazer). A thread do lançador tem a mesma pilha, para o caso de
        // o trabalho ter de rodar nela.
        public static readonly Starter Deep = new Starter(delegate(Action a)
        {
            // como no pool com Task.Run, uma exceção que escapar não encerra o processo: fica registrada
            var t = new Thread(delegate()
            {
                try { a(); }
                catch (Exception ex) { Log.Error("Lançador", ex); }
            }, Tuning.JobStackBytes) { IsBackground = true, Name = "pg-desfazer" };
            t.Start();
        }, Tuning.JobStackBytes, "pg-lançador-fundo");

        // Roda cada pedido na própria thread do lançador, um depois do outro e na ordem: gravações de configuração, linhas
        // do registro e o início de threads que a interface não deve criar ela mesma.
        // A exceção do trabalho fica aqui dentro: não é falha de lançamento, e ele não pode rodar duas vezes.
        public static readonly Starter Serial = new Starter(delegate(Action a)
        {
            try { a(); }
            catch (Exception ex) { Log.Error("Em fila", ex); }
        }, 0, "pg-em-fila");

        // Chamar cedo, na abertura, para as threads dos lançadores nascerem ali e não no primeiro pedido.
        public static void Init() { }

        readonly Action<Action> _launch;
        readonly Queue<Action> _queue = new Queue<Action>();
        readonly object _lock = new object();

        public Starter(Action<Action> launch) : this(launch, 0, "pg-lançador") { }

        public Starter(Action<Action> launch, int stackBytes, string name)
        {
            _launch = launch;
            var t = new Thread(Loop, stackBytes) { IsBackground = true, Name = name };
            t.Start();
        }

        public void Run(Action work)
        {
            if (work == null) return;
            lock (_lock)
            {
                _queue.Enqueue(work);
                if (_queue.Count == 1) Monitor.Pulse(_lock);
            }
        }

        void Loop()
        {
            while (true)
            {
                Action next;
                lock (_lock)
                {
                    while (_queue.Count == 0) Monitor.Wait(_lock);
                    next = _queue.Dequeue();
                }
                try { _launch(next); }
                catch (Exception ex)
                {
                    Log.Error("Lançador", ex);
                    try { next(); }
                    catch (Exception inner) { Log.Error("Lançador", inner); }
                }
            }
        }
    }
}
