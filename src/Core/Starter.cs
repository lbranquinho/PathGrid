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
        // o trabalho ter de rodar nela. Essa pilha o .NET Framework já compromete inteira quando a thread nasce (16 MB
        // de memória do processo, medidos): por isso este lançador só tem thread enquanto há pedido (ver onDemand).
        public static readonly Starter Deep = new Starter(delegate(Action a)
        {
            // como no pool com Task.Run, uma exceção que escapar não encerra o processo: fica registrada
            var t = new Thread(delegate()
            {
                try { a(); }
                catch (Exception ex) { Log.Error("Lançador", ex); }
            }, Tuning.JobStackBytes) { IsBackground = true, Name = "pg-desfazer" };
            t.Start();
        }, Tuning.JobStackBytes, "pg-lançador-fundo", true);

        // Roda cada pedido na própria thread do lançador, um depois do outro e na ordem: gravações de configuração, linhas
        // do registro e o início de threads que a interface não deve criar ela mesma.
        // A exceção do trabalho fica aqui dentro: não é falha de lançamento, e ele não pode rodar duas vezes.
        public static readonly Starter Serial = new Starter(delegate(Action a)
        {
            try { a(); }
            catch (Exception ex) { Log.Error("Em fila", ex); }
        }, 0, "pg-em-fila");

        // Chamar cedo, na abertura, para as threads dos lançadores nascerem ali e não no primeiro pedido (menos a do
        // Deep, que só existe enquanto há pedido).
        public static void Init() { }

        readonly Action<Action> _launch;
        readonly Queue<Action> _queue = new Queue<Action>();
        readonly object _lock = new object();
        readonly int _stackBytes;
        readonly string _name;
        readonly bool _onDemand;
        bool _alive;   // onDemand: há uma thread do lançador viva ou pedida (sob _lock)

        public Starter(Action<Action> launch) : this(launch, 0, "pg-lançador") { }

        public Starter(Action<Action> launch, int stackBytes, string name) : this(launch, stackBytes, name, false) { }

        // onDemand: a thread do lançador nasce no primeiro pedido (quem a cria é a thread do Starter.Serial, nunca a de
        // quem pediu) e termina quando a fila esvazia; o pedido seguinte cria outra. Para um lançador de pilha grande e
        // uso raro, que parado não deve ocupar memória.
        public Starter(Action<Action> launch, int stackBytes, string name, bool onDemand)
        {
            _launch = launch;
            _stackBytes = stackBytes;
            _name = name;
            _onDemand = onDemand;
            if (!onDemand) StartThread();
        }

        // Para os testes: há uma thread deste lançador viva ou a caminho?
        internal bool ThreadAlive { get { lock (_lock) return !_onDemand || _alive; } }

        void StartThread()
        {
            var t = new Thread(Loop, _stackBytes) { IsBackground = true, Name = _name };
            t.Start();
        }

        public void Run(Action work)
        {
            if (work == null) return;
            bool start = false;
            lock (_lock)
            {
                _queue.Enqueue(work);
                if (_onDemand)
                {
                    if (!_alive) { _alive = true; start = true; }
                }
                else if (_queue.Count == 1) Monitor.Pulse(_lock);
            }
            if (start) Serial.Run(StartOnDemand);
        }

        // Na thread do Starter.Serial. Se a thread não pôde nascer, a fila roda aqui mesmo: o trabalho nunca some.
        void StartOnDemand()
        {
            try { StartThread(); }
            catch (Exception ex)
            {
                Log.Error("Lançador", ex);
                Loop();
            }
        }

        void Loop()
        {
            while (true)
            {
                Action next;
                lock (_lock)
                {
                    if (_onDemand && _queue.Count == 0) { _alive = false; return; }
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
