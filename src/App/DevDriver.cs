#if DEV
using PathGrid.Core;
using PathGrid.UI;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace PathGrid.App
{
    // Condutor de teste da versão de desenvolvimento: abre a janela, espera os dois painéis listarem, tira a foto e sai,
    // sem ninguém na tela. /left= e /right= escolhem a pasta de cada painel (vazio = Este Computador), /select= seleciona
    // no painel esquerdo, /do=m5 mede a meta M5 no painel esquerdo e /do=ocultos mostra os itens ocultos.
    // /do= também roda comandos de arquivo, com o painel esquerdo ativo e o direito como o outro: copy, move, delete, undo,
    // newfolder:<nome>, rename:<novo> (o item em foco), clipcopy e clipcut (a seleção esquerda para a área de transferência)
    // e paste (cola no painel esquerdo). Pode vir várias vezes; cada comando espera a fila ficar ociosa, o
    // que ele disparou terminar e os dois painéis relerem, e escreve uma linha na saída.
    // Para olhar a tela: copy& (começa a copiar sem esperar), zip& (o mesmo para compactar), wait (espera tudo terminar), edit (F2 no item em foco),
    // tema (troca o tema sem gravar), shot:<png> (foto da janela agora), confirm:<png>[:sim][:tecla] (Shift+Del, foto do pedido de
    // confirmação e Cancelar; com :sim, Excluir; com :tecla, pela tecla no controle em foco), properties:<png> (Alt+Enter; confere se a janela continua respondendo, tira a foto e fecha),
    // rolar:<linhas> (rola a lista esquerda; negativo sobe), digitar:<texto> e tecla:<alt+left|ctrl+r|esc...> (no controle em foco,
    // sem sair do processo), sobre:<linha do painel direito ou ->[:ctrl|:shift] e soltar (arrastar a seleção esquerda para o
    // painel direito, simulado dentro do processo pelos mesmos eventos de soltar), teclas:<c|x|v...> (copiar, recortar e
    // colar chamados em seguida, sem esperar um pelo outro).
    // Menu de botão direito: menuprobe (monta o menu da seleção esquerda, ou do fundo da pasta sem seleção, sem mostrar, e
    // lista os verbos; código 1 se não montou) e menu:<png>[:teclado] (abre o menu de verdade, tira a foto e o fecha sem
    // escolher nada) e menuverb:<verbo> (escolhe o comando com esse verbo sem mostrar o menu).
    // Fila: selecionar:<padrão> (troca a seleção esquerda), aguardar:<ms>, travar:<ms> (prende a thread da interface, para o vigia M2), filatexto (as linhas do painel da fila),
    // fila:<linha>:<botão> e fila:limpar (os botões do painel), fechar:<png>[:continuar] (pede para fechar e responde a
    // pergunta das cópias em andamento), copiapresa:<ms> (copia a seleção para a direita com a primeira gravação presa,
    // como um dispositivo que não responde) e fecharpresa:<png>:<esperar|sair> (fecha com ela presa e responde a pergunta
    // do prazo). /shotAfterMs=<ms>: foto extra <shot>-meio.png esse tempo depois do último /do=.
    // Detalhes: resolve:<replace|skip|keepboth|newer> e retry (os botões da janela de detalhes do último trabalho, sobre
    // todos os conflitos ou erros; espera terminar e escreve o resultado), detailshot:<png>[:conflitos|:erros|:resumo] e
    // optionsshot:<png>[:substituir][:semlixeira] (o diálogo de Shift+F5, foto e Cancelar).
    // Fase 2: opcoes:<png>[:instalado][:alternar] (a janela de Opções sobre um registro de teste, que o comando cria e
    // apaga; :instalado faz de conta que este executável é o instalado, :alternar clica na caixa antes da foto),
    // admin:<png>:<recusar|rodar> (Repetir como administrador no último trabalho: recusar faz de conta que o dono disse
    // não no UAC; rodar tira as negações de acesso da pasta da direita e inicia a cópia do pedido sem elevar) e
    // segundoplano:<png>[:abrir] (pede para fechar com cópia rodando, fotografa a pergunta e escolhe continuar em segundo
    // plano; escreve o texto do ícone e os balões; com :abrir traz a janela de volta como uma segunda abertura faria e
    // segue; sem, espera o programa sair sozinho) e
    // tabelafontes (diz se a tabela de fontes do GDI+ já tinha sido carregada; a medida a carrega).
    // Fase 3: /aparelho=<pasta>[:leitura][:lento] põe um celular de mentira no lugar dos de verdade (a pasta vira o
    // armazenamento dele; ver DevDevice). Os caminhos dele começam com "aparelho:\Celular de teste\Armazenamento interno".
    // Fase 4, abas: /abas abre com as abas salvas em dev-settings (sem ele, cada execução começa com uma aba por lado).
    // aba:<e|d>:<ação> age nas abas do lado esquerdo ou direito: nova[:<pasta>], fechar[:<n>], outras[:<n>], duplicar[:<n>],
    // reabrir, ir:<n>, prox, ant, mover:<de>:<para>, meio:<n> (clique do meio na faixa), x:<n> (clique no X),
    // arrastar:<de>:<para> (com o mouse, na faixa), menu:<n>:<png> (o menu da aba, foto, e fecha) e tecla:<ctrl+t|...>
    // (a tecla, com o foco na lista desse lado). <n> conta a partir de 1. Cada uma espera a aba da frente listar e
    // escreve as abas do lado. abas: escreve as abas dos dois lados.
    // Fase 4, miniaturas: modo:<grande|medio|detalhes>[:d] troca o modo de exibição da aba da frente (do lado esquerdo;
    // com :d, do direito), como o menu Visualizar; miniaturas[:d] espera a fila das miniaturas esvaziar e escreve o modo,
    // a grade e as contas; miniatura:<nome> diz o que o quadro desse item mostra; miniaturalenta:<nome>:<ms> faz a
    // extração dos arquivos com <nome> no caminho demorar <ms> (para o prazo);
    // medirrolagem:<passos>[:pagina|acima|linha|roda|tecla[:<ms>]] rola a lista esquerda passo a passo (uma página pela barra,
    // para baixo ou para cima, uma linha pela barra, um dente da roda ou Page Down; um passo a cada <ms>, 15 se não vier), pintando a cada um, e
    // escreve quanto a interface levou em cada passo (os 5 primeiros um a um, rolar e pintar em separado);
    // clicar:<nome>[:nome] clica com o botão esquerdo no quadro do item (no meio da miniatura, ou no pé do nome).
    // Tema: ativar:<e|d> deixa o painel esquerdo ou o direito como o ativo daqui em diante (para as fotos).
    static class DevDriver
    {
        public static string Left, Right, Select, ShotFile;
        public static readonly List<string> Do = new List<string>();
        public static bool Exit;
        public static bool KeepTabs;   // /abas: abre com as abas salvas
        public static int ExitCode;
        public static int ShotAfterMs = -1;   // /shotAfterMs: foto extra (<shot>-meio.png) esse tempo depois do último /do=
        static bool _middlePending;
        static bool _rightActive;   // ativar:d: o painel direito fica como o ativo

        static string _theme;
        static MainForm _form;
        static bool _finished, _leftLoaded, _rightLoaded, _ready;
        const int PaintDelayMs = 600, TimeoutMs = 30000, CommandTimeoutMs = 120000, PollMs = 50;

        // comandos de arquivo
        static readonly List<string> _commands = new List<string>();
        static Action _onBothLoaded;
        static bool _waitLeft, _waitRight;

        // As fases da abertura na thread da interface, em ms desde o início do processo; saem numa linha "ui-abertura" do
        // registro quando a janela aparece.
        static readonly System.Diagnostics.Stopwatch _phaseClock = new System.Diagnostics.Stopwatch();
        static readonly System.Text.StringBuilder _phases = new System.Text.StringBuilder();
        static double _phaseBase, _phaseLast;

        public static void Phase(string name)
        {
            if (!_phaseClock.IsRunning)
            {
                try { _phaseBase = (DateTime.Now - System.Diagnostics.Process.GetCurrentProcess().StartTime).TotalMilliseconds; }
                catch (Exception) { }
                _phaseClock.Start();
            }
            double now = _phaseBase + _phaseClock.Elapsed.TotalMilliseconds;
            _phases.Append(_phases.Length > 0 ? "; " : "").Append(name).Append(" +").Append((now - _phaseLast).ToString("0")).Append(" = ").Append(now.ToString("0"));
            _phaseLast = now;
        }

        public static void PhasesDone()
        {
            Phase("janela visível");
        }

        // Os dois painéis listaram pela primeira vez: a última fase é a pintura com as listas, e a linha vai para o registro.
        static bool _phasesWritten, _phasesPainted;

        static void PhasesListed()
        {
            if (_phasesWritten) return;
            _phasesWritten = true;
            Phase("painéis listados");
        }

        // A pintura com as listas, forçada para o relógio parar no fim dela (sem isto ela viria depois, quando a fila de
        // mensagens esvaziasse).
        static void PhasesPainted()
        {
            if (_phasesPainted) return;
            _phasesPainted = true;
            _form.Update();
            Phase("listas pintadas");
            string line = "fases (ms): " + _phases + " | fontes: " + Theme.FontKeys;
            Starter.Serial.Run(delegate { UiTrace.Write("ui-abertura", line); });
        }

        // Antes de qualquer leitura das configurações. Devolve false se a linha de comando tem erro (já relatado).
        public static bool Parse(string[] args)
        {
            Phase("Main (desde o início do processo)");
            if (args.Length == 0) return true;
            // testes nunca mexem nas configurações reais do dono
            Settings.Dir = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "dev-settings");
            foreach (string arg in args)
            {
                int eq = arg.IndexOf('=');
                string name = (eq < 0 ? arg : arg.Substring(0, eq)).ToLowerInvariant();
                string value = eq < 0 ? null : arg.Substring(eq + 1);
                switch (name)
                {
                    case "/left": Left = value; break;
                    case "/right": Right = value; break;
                    case "/select": Select = value; break;
                    case "/do":
                        if (!KnownDo(value)) return Fail("/do desconhecido: " + arg);
                        Do.Add(value);
                        if (value != "m5" && value != "ocultos") _commands.Add(value);
                        break;
                    case "/exit":
                        if (value != null) return Fail("/exit não leva valor: " + arg);
                        Exit = true;
                        break;
                    case "/abas":
                        if (value != null) return Fail("/abas não leva valor: " + arg);
                        KeepTabs = true;
                        break;
                    case "/theme":
                        if (value != "dark" && value != "light") return Fail("/theme aceita dark ou light: " + arg);
                        _theme = value;
                        break;
                    case "/shot":
                        if (string.IsNullOrEmpty(value)) return Fail("/shot precisa do nome do arquivo .png");
                        try { ShotFile = Path.GetFullPath(value); }
                        catch (Exception ex) { return Fail("caminho inválido em /shot: " + ex.Message); }
                        break;
                    case "/aparelho":
                        {
                            // um celular de mentira no lugar dos de verdade: <pasta>[:leitura][:lento] (ver DevDevice)
                            string folder = value ?? "";
                            bool readOnly = false, slow = false;
                            for (bool more = true; more; )
                            {
                                more = false;
                                if (folder.EndsWith(":leitura", StringComparison.Ordinal)) { readOnly = more = true; folder = folder.Substring(0, folder.Length - 8); }
                                if (folder.EndsWith(":lento", StringComparison.Ordinal)) { slow = more = true; folder = folder.Substring(0, folder.Length - 6); }
                            }
                            if (!Directory.Exists(folder)) return Fail("/aparelho precisa de uma pasta que existe: " + arg);
                            DeviceLocation.Use(new DevDevice(folder, readOnly, slow));
                        }
                        break;
                    case "/shotafterms":
                        if (!int.TryParse(value, out ShotAfterMs) || ShotAfterMs < 0) return Fail("/shotAfterMs espera um número de ms: " + arg);
                        break;
                    default:
                        return Fail("opção desconhecida: " + arg);
                }
            }
            if (ShotAfterMs >= 0 && ShotFile == null) return Fail("/shotAfterMs precisa de /shot (a foto do meio leva o nome dela com -meio)");
            return true;
        }

        static bool KnownDo(string v)
        {
            if (v == null) return false;
            switch (v)
            {
                case "m5": case "ocultos": case "copy": case "move": case "delete": case "undo":
                case "copy&": case "wait": case "edit": case "tema": case "delete2": case "copy2":
                case "clipcopy": case "clipcut": case "paste": case "retry":
                case "zip": case "unzip": case "unzipdir": case "zip&":
                    return true;
            }
            if (v == "marcacao" || v == "soltar" || v == "censo" || v == "falharordenar" || v == "menuprobe" || v == "filatexto" || v == "favlista" || v == "tabelafontes" || v == "comparar" || v == "compsel" || v == "compfim" || v == "compver" ||
                v == "ejetarver" || v == "abas" || v == "buscaver" || v == "buscacancelar" || v == "buscafechar" || v == "buscalocal" || v == "buscacaixa" || v == "miniaturas") return true;
            foreach (string p in new[] { "newfolder:", "rename:", "shot:", "confirm:", "properties:", "rolar:", "digitar:", "tecla:", "botao:", "sobre:", "teclas:", "menu:", "menuverb:",
                "selecionar:", "reentrar:", "ordenar:", "abrir:", "medir:", "foco:", "conferir:", "fila:", "aguardar:", "usar:", "fechar:", "travar:", "copiapresa:", "fecharpresa:", "sessao:", "resolve:", "detailshot:", "optionsshot:", "barramenu:", "favmenu:", "favabrir:", "favremover:", "opcoes:", "admin:", "segundoplano:", "zipcancel:", "lote:", "comparar:", "buscar:", "buscar&:", "buscalenta:", "aba:", "ejetar:", "modo:", "miniaturas:", "miniatura:", "miniaturalenta:", "medirrolagem:", "clicar:", "ativar:" })
                if (v.StartsWith(p, StringComparison.Ordinal) && v.Length > p.Length) return true;
            return false;
        }

        // Depois de Theme.Init: o tema pedido vale só para esta execução, sem gravar.
        public static void ApplyTheme()
        {
            if (_theme != null) Theme.Use(_theme == "dark");
        }

        // Antes de a janela abrir: as pastas pedidas valem só para esta execução (as configurações já foram desviadas).
        public static void Attach(MainForm form)
        {
            _form = form;
            if (Left != null) form.StartLeft = Left;
            if (Right != null) form.StartRight = Right;
            if (Do.Contains("ocultos")) form.StartShowHidden = true;
            // as abas de uma execução anterior não entram num roteiro que não as pediu
            if (!KeepTabs) { form.StartLeftTabs = null; form.StartRightTabs = null; }
            else
            {
                // a pasta da aba da frente é a salva, a não ser que o roteiro peça outra
                if (Left == null && form.StartLeftTabs != null && form.StartLeftTabs.Count > 0) form.StartLeft = form.StartLeftTabs[form.StartLeftTab].Path;
                if (Right == null && form.StartRightTabs != null && form.StartRightTabs.Count > 0) form.StartRight = form.StartRightTabs[form.StartRightTab].Path;
            }
            if (Do.Contains("m5"))
            {
                // a meta M5 é sobre listar uma pasta; "Este Computador" não conta
                if (string.IsNullOrEmpty(form.StartLeft))
                    Fail("/do=m5 precisa de uma pasta no painel esquerdo (/left=caminho); a medição não foi feita");
                else form.LeftPane.MeasureM5 = true;
            }
            // vale o painel da aba que está na frente de cada lado; as abas de trás listam sem ninguém esperar por elas
            form.PaneLoaded += delegate(Pane p)
            {
                if (p == form.LeftPane) { _leftLoaded = true; if (_waitLeft) { _waitLeft = false; BothLoaded(); } OnLoaded(); }
                else if (p == form.RightPane) { _rightLoaded = true; if (_waitRight) { _waitRight = false; BothLoaded(); } OnLoaded(); }
            };
            if (ShotFile == null && !Exit) return;
            var timeout = new Timer { Interval = TimeoutMs };
            timeout.Tick += delegate
            {
                timeout.Dispose();
                if (_finished || _ready) return;
                Fail("tempo esgotado: os painéis não terminaram de listar em " + (TimeoutMs / 1000) + " s (esquerdo: " +
                    PaneState(form.LeftPane, _leftLoaded) + ", direito: " + PaneState(form.RightPane, _rightLoaded) + ")");
                Finish();
            };
            timeout.Start();
        }

        static string PaneState(Pane p, bool loadedOnce)
        {
            string where = p.CurrentPath.Length == 0 ? "Este Computador" : p.CurrentPath;
            return where + (p.IsLoading ? " carregando" : loadedOnce ? " pronto" : " sem listar");
        }

        // Os dois painéis listaram (um redirecionamento por falha conta só quando a pasta final termina).
        static void OnLoaded()
        {
            if (_ready || !_leftLoaded || !_rightLoaded || _form.LeftPane.IsLoading || _form.RightPane.IsLoading) return;
            _ready = true;
            PhasesListed();
            // Quem chama é a entrega da listagem do painel, no meio de uma mensagem da interface. O que o condutor faz em
            // seguida vai em outras mensagens, como a pintura e a tecla de quem usa o programa: a pintura forçada da
            // medição numa (pedida à janela; a entrega é um pedido ao painel), a seleção e o primeiro comando em outra
            // (a batida de um relógio, que como uma tecla só chega depois dos pedidos e das pinturas pendentes). Tudo
            // junto dentro da entrega somava mais de 100 ms numa mensagem só e o vigia da M2 acusava uma travada que só
            // existe com o condutor (medido em 12/12 com 20.000 itens: 105 a 120 ms).
            Post(delegate
            {
                PhasesPainted();
                After(1, delegate
                {
                    if (_finished || _form.IsDisposed) return;
                    if (Select != null) _form.LeftPane.List.SelectMatching(Select);
                    if (_commands.Count == 0) ScheduleMiddleShot();
                    RunCommand(0);
                });
            });
        }

        // Na próxima mensagem da interface (nada, se a janela já fechou).
        static void Post(Action a)
        {
            try { _form.BeginInvoke((Action)delegate { if (!_finished && !_form.IsDisposed) a(); }); }
            catch (InvalidOperationException) { }
        }

        // /shotAfterMs: a foto do meio, contada do começo do último comando (que pode esperar a cópia terminar).
        static void ScheduleMiddleShot()
        {
            if (ShotAfterMs < 0) return;
            _middlePending = true;
            string file = Path.Combine(Path.GetDirectoryName(ShotFile), Path.GetFileNameWithoutExtension(ShotFile) + "-meio.png");
            After(Math.Max(1, ShotAfterMs), delegate
            {
                Job job = Commands.LastJob;
                string state = job == null ? "nenhum trabalho" : "último trabalho " + job.Snapshot().State;
                SaveShot(_form, file, delegate(string e)
                {
                    _middlePending = false;
                    Out("shotAfterMs: " + (e ?? file) + " (" + state + "; fila: " + _form.Queue.RowCount + " linhas)");
                    string rows = _form.Queue.Describe();
                    if (rows != "") Out(rows);
                });
            });
        }

        // Depois dos comandos: a foto espera a janela terminar de pintar.
        static void AfterCommands()
        {
            if (ShotFile == null && !Exit) return;
            var wait = new Timer { Interval = PaintDelayMs };
            wait.Tick += delegate
            {
                if (_savingShots > 0 || _middlePending) return;   // uma foto pedida por shot:, confirm: ou /shotAfterMs ainda por gravar
                if (_form.LeftPane.Measuring) return;             // a medição da meta M5 vai em várias mensagens
                wait.Dispose();
                if (ShotFile != null) TakeShot();
                else Finish();
            };
            wait.Start();
        }

        // ------------------------------------------------------------ comandos de arquivo

        static void RunCommand(int i)
        {
            if (_finished) return;
            if (i >= _commands.Count) { AfterCommands(); return; }
            if (i == _commands.Count - 1) ScheduleMiddleShot();
            string cmd = _commands[i];
            string name = cmd.IndexOf(':') < 0 ? cmd : cmd.Substring(0, cmd.IndexOf(':'));
            string arg = cmd.IndexOf(':') < 0 ? null : cmd.Substring(cmd.IndexOf(':') + 1);
            Job before = Commands.LastJob;
            Commands.LastMessage = null;
            string result = null;
            bool failed = false;
            Pane left = _form.LeftPane;
            if (_rightActive)
            {
                // ativar:d ficou valendo: o painel direito é o ativo (para as fotos do tema)
                _form.RightPane.List.Focus();
                _form.SetActive(_form.RightPane);
            }
            else
            {
                _form.SetActive(left);
                if (!left.Renaming && !left.SearchBoxFocused) left.List.Focus();   // a caixa da busca aberta por tecla:ctrl+f fica com o foco
            }
            if (RunVisual(i, name, arg)) return;
            switch (name)
            {
                case "copy":
                    {
                        var start = System.Diagnostics.Stopwatch.StartNew();
                        Commands.CopyToOther(_form, false);
                        long called = start.ElapsedMilliseconds;
                        if (Commands.LastJob != null && Commands.LastJob != before) WatchStart(Commands.LastJob, start, called);
                    }
                    break;
                case "move":
                    _moveClock = System.Diagnostics.Stopwatch.StartNew();
                    Commands.MoveToOther(_form, false);
                    break;
                case "delete": Commands.Delete(_form, false); break;
                case "undo": Commands.Undo(_form); break;
                case "clipcopy": Commands.ClipboardCopy(_form, false); break;
                case "clipcut": Commands.ClipboardCopy(_form, true); break;
                case "paste": Commands.Paste(_form); break;
                case "zip": Commands.Compress(_form); break;
                case "unzip": Commands.Extract(_form, false); break;
                case "unzipdir": Commands.Extract(_form, true); break;
                case "newfolder":
                    Commands.CreateFolder(_form, left, arg, false, delegate(string created)
                    {
                        result = created != null ? "Criada " + created : Commands.LastMessage;
                        failed = created == null;
                    });
                    break;
                case "rename":
                    Item it = left.List.FocusedItemOrNull;
                    if (it == null) { result = "nenhum item em foco"; failed = true; break; }
                    Commands.RenameTo(_form, left, it.Path, arg, delegate(string error)
                    {
                        result = error ?? "Renomeado para " + arg;
                        failed = error != null;
                    });
                    break;
            }
            var clock = System.Diagnostics.Stopwatch.StartNew();
            WaitSettled(clock, delegate
            {
                string line;
                if (name == "copy" || name == "move" || name == "delete" || name == "paste" || name == "zip" || name == "unzip" || name == "unzipdir")
                {
                    Job job = Commands.LastJob;
                    if (job == null || job == before) line = "nenhum trabalho (" + Commands.LastMessage + ")";
                    else
                    {
                        JobProgress p = job.Snapshot();
                        line = p.State + " copiados=" + p.Copied + " iguais=" + p.Identical + " conflitos=" + p.Conflicts + " erros=" + p.Errors;
                        if (Commands.LastMessage != null) line += " | " + Commands.LastMessage;   // trabalho instantâneo
                        string startLine = _startLine;
                        if (startLine != null) line += " | " + startLine;
                        _startLine = null;
                    }
                }
                else if (name == "undo" || name == "clipcopy" || name == "clipcut") line = Commands.LastMessage;
                else line = result ?? "sem resposta";
                if (failed) ExitCode = 1;
                if (name == "move" && _moveClock != null) line += " | " + _moveClock.ElapsedMilliseconds + " ms até tudo assentar";
                Out(name + ": " + line);
                RunCommand(i + 1);
            });
        }

        // Os comandos para olhar a tela. true: tratado aqui (e ele mesmo segue para o próximo).
        static bool RunVisual(int i, string name, string arg)
        {
            Pane left = _form.LeftPane;
            Action next = delegate { RunCommand(i + 1); };
            switch (name)
            {
                case "copy&":
                    Commands.CopyToOther(_form, false);
                    Out("copy&: " + (Commands.LastJob != null ? "começou" : Commands.LastMessage));
                    next();
                    return true;
                case "zip&":
                    // começa a compactar sem esperar (a consulta do nome livre é fora da thread da interface: o
                    // trabalho entra na fila logo depois)
                    Commands.Compress(_form);
                    Out("zip&: pedido");
                    next();
                    return true;
                case "wait":
                    WaitSettled(System.Diagnostics.Stopwatch.StartNew(), delegate { Out("wait: tudo terminou"); next(); });
                    return true;
                case "edit":
                    Commands.Rename(_form);
                    After(500, delegate { Out("edit: " + (left.Renaming ? "caixa aberta" : Commands.LastMessage)); next(); });
                    return true;
                case "ativar":
                    // ativar:<e|d>: qual painel fica ativo daqui em diante (os outros comandos continuam agindo no esquerdo)
                    if (arg != "e" && arg != "d") { Fail("ativar:<e|d>: " + arg); Finish(); return true; }
                    _rightActive = arg == "d";
                    Pane now = _rightActive ? _form.RightPane : left;
                    now.List.Focus();
                    _form.SetActive(now);
                    After(300, delegate { Out("ativar: " + (_form.Active == _form.RightPane ? "direito" : "esquerdo")); next(); });
                    return true;
                case "tema":
                    Theme.Use(!Theme.P.Dark);
                    After(400, delegate
                    {
                        Out("tema: " + (Theme.P.Dark ? "escuro" : "claro") + (left.Renaming ? ", caixa do nome aberta" : ""));
                        next();
                    });
                    return true;
                case "shot":
                    // a janela já está pintada; esperar pouco pega um trabalho rápido ainda no meio
                    After(100, delegate
                    {
                        Job job = Commands.LastJob;
                        string when = job == null ? "" : " (último trabalho: " + job.Snapshot().State + ")";
                        SaveShot(_form, arg, delegate(string e) { Out("shot: " + (e ?? arg) + when); next(); });
                    });
                    return true;
                case "confirm":
                    bool byKey = arg.EndsWith(":tecla", StringComparison.Ordinal);
                    if (byKey) arg = arg.Substring(0, arg.Length - 6);
                    Job before = Commands.LastJob;
                    string seen = null;
                    // o pedido de confirmação é modal: o relógio da janela continua batendo dentro dele
                    After(1200, delegate
                    {
                        foreach (Form x in Application.OpenForms)
                            if (x != _form && x.Visible)
                            {
                                seen = x.Text;
                                Form dlg = x;
                                bool yes = arg.EndsWith(":sim", StringComparison.Ordinal);
                                SaveShot(dlg, yes ? arg.Substring(0, arg.Length - 4) : arg, delegate(string e) { if (e != null) Out("confirm: " + e); });
                                if (yes) dlg.DialogResult = DialogResult.OK;   // Excluir
                                else dlg.Close();   // Cancelar
                                break;
                            }
                    });
                    if (byKey) Out("confirm: Shift+Del " + PressKey("shift+delete"));
                    else Commands.Delete(_form, true);
                    // depois da foto (a gravação ainda pode estar em andamento: wait ou o fim esperam)
                    After(800, delegate
                    {
                        Out("confirm: " + (seen == null ? "nenhum pedido apareceu (" + Commands.LastMessage + ")"
                            : "\"" + seen + "\" " + arg + (Commands.LastJob == before ? ", cancelado sem excluir" : ", EXCLUIU")));
                        next();
                    });
                    return true;
                case "properties":
                    Properties(arg, next);
                    return true;
                case "rolar":
                    int lines;
                    if (!int.TryParse(arg, out lines)) { Fail("rolar:<linhas> espera um número: " + arg); Finish(); return true; }
                    for (int k = 0; k < Math.Abs(lines); k++)
                        SendMessageW(left.List.Handle, 0x115 /*WM_VSCROLL*/, (UIntPtr)(uint)(lines > 0 ? 1 : 0) /*SB_LINEDOWN/UP*/, IntPtr.Zero);
                    After(300, delegate { Out("rolar: " + lines + "; " + EditState(left)); next(); });
                    return true;
                case "digitar":
                    // caracteres para o controle em foco desta janela (nada sai do processo)
                    Control target = Focused();
                    if (target != null)
                        foreach (char ch in arg) SendMessageW(target.Handle, 0x102 /*WM_CHAR*/, (UIntPtr)(uint)ch, IntPtr.Zero);
                    After(300, delegate { Out("digitar: " + arg + " em " + Describe(target) + "; " + EditState(left)); next(); });
                    return true;
                case "delete2":
                case "copy2":
                    // a tecla repetida: o segundo pedido chega com a consulta à Lixeira do primeiro ainda a caminho
                    int startedBefore = Commands.Started;
                    for (int k = 0; k < 2; k++)
                        if (name == "delete2") Commands.Delete(_form, false); else Commands.CopyToOther(_form, false);
                    WaitSettled(System.Diagnostics.Stopwatch.StartNew(), delegate
                    {
                        Out(name + ": trabalhos começados=" + (Commands.Started - startedBefore) + " | " + Commands.LastMessage);
                        next();
                    });
                    return true;
                case "botao":
                    // o clique do botão da barra, pelo mesmo evento do mouse
                    PButton b = arg == "copiar" ? _form.CopyButton : arg == "mover" ? _form.MoveButton : arg == "renomear" ? _form.RenameButton
                        : arg == "novapasta" ? _form.NewFolderButton : arg == "excluir" ? _form.DeleteButton : null;
                    if (b == null) { Fail("botao: copiar, mover, renomear, novapasta ou excluir: " + arg); Finish(); return true; }
                    Job beforeClick = Commands.LastJob;
                    Commands.LastMessage = null;
                    typeof(Control).GetMethod("OnClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                        .Invoke(b, new object[] { EventArgs.Empty });
                    WaitSettled(System.Diagnostics.Stopwatch.StartNew(), delegate
                    {
                        Out("botao: " + arg + "; " + (Commands.LastJob == beforeClick ? "nenhum trabalho" : "trabalho começou") +
                            "; mensagem: " + (Commands.LastMessage ?? "nenhuma") + "; " + EditState(left));
                        next();
                    });
                    return true;
                case "teclas":
                    // Ctrl+C (c), Ctrl+X (x) e Ctrl+V (v) em seguida, sem esperar um pelo outro, como teclas rápidas
                    int startedBeforeKeys = Commands.Started;
                    foreach (char ch in arg)
                    {
                        if (ch == 'c') Commands.ClipboardCopy(_form, false);
                        else if (ch == 'x') Commands.ClipboardCopy(_form, true);
                        else if (ch == 'v') Commands.Paste(_form);
                        else { Fail("teclas: só c, x e v: " + arg); Finish(); return true; }
                    }
                    WaitSettled(System.Diagnostics.Stopwatch.StartNew(), delegate
                    {
                        Out("teclas: " + arg + "; trabalhos começados=" + (Commands.Started - startedBeforeKeys) + " | " + Commands.LastMessage);
                        next();
                    });
                    return true;
                case "sobre":
                    // arrastar simulado dentro do processo: a seleção esquerda entra na lista direita e para sobre a linha
                    // <nome> (ou "-" = área vazia), com :ctrl ou :shift opcional
                    string over;
                    if (!DragOverRight(arg, out over)) { Fail("sobre: " + over); Finish(); return true; }
                    After(300, delegate { Out("sobre: " + over); next(); });
                    return true;
                case "soltar":
                    if (_drag == null) { Fail("soltar sem sobre: antes"); Finish(); return true; }
                    Job beforeDrop = Commands.LastJob;
                    Commands.LastMessage = null;
                    var drop = new DragEventArgs(_drag.Data, _drag.KeyState, _drag.X, _drag.Y, _drag.AllowedEffect, DragDropEffects.None);
                    _drag = null;
                    RaiseDrag("OnDragDrop", drop);
                    WaitSettled(System.Diagnostics.Stopwatch.StartNew(), delegate
                    {
                        string what;
                        if (Commands.LastJob == beforeDrop) what = "nenhum trabalho" + (Commands.LastMessage != null ? " (" + Commands.LastMessage + ")" : "");
                        else
                        {
                            JobProgress jp = Commands.LastJob.Snapshot();
                            what = Commands.LastJob.Spec.Kind + " para " + Commands.LastJob.Spec.DestDir + ": " + jp.State + " copiados=" + jp.Copied +
                                " erros=" + jp.Errors + (Commands.LastMessage != null ? " | " + Commands.LastMessage : "");
                        }
                        Out("soltar: devolvido a quem arrastou=" + drop.Effect + "; " + what);
                        next();
                    });
                    return true;
                case "tecla":
                    string sent = PressKey(arg);
                    After(500, delegate { Out("tecla: " + arg + " " + sent + "; " + EditState(left)); next(); });
                    return true;
                case "ordenar":
                    // o clique no cabeçalho da coluna (nome, tamanho, data ou tipo) do painel esquerdo
                    int col = arg == "nome" ? 0 : arg == "tamanho" ? 1 : arg == "data" ? 2 : arg == "tipo" ? 3 : -1;
                    if (col < 0) { Fail("ordenar: nome, tamanho, data ou tipo: " + arg); Finish(); return true; }
                    var sortClock = System.Diagnostics.Stopwatch.StartNew();
                    left.List.ClickHeader(col);
                    long clickMs = sortClock.ElapsedMilliseconds;
                    After(300, delegate
                    {
                        Out("ordenar: " + arg + "; clique " + clickMs + " ms; primeiro " + (left.List.Model.Count > 0 ? left.List.Model[0].Name : "-") +
                            "; " + left.List.Model.Count + " de " + left.List.Model.Total + " à vista; " + left.List.SelectedCount + " selecionados; linha de estado: " + _form.StatusText);
                        next();
                    });
                    return true;
                case "medir":
                    if (arg == "caminhos")
                    {
                        // o que F5/F6 fazem antes de montar o trabalho: ler a seleção e montar os caminhos
                        var mclock = System.Diagnostics.Stopwatch.StartNew();
                        IList<Item> msel = left.Selection;
                        double selMs = mclock.Elapsed.TotalMilliseconds;
                        mclock.Restart();
                        List<string> mpaths = Commands.PathsForTest(msel);
                        Out("medir: seleção " + msel.Count + " itens " + selMs.ToString("0.0") + " ms; caminhos " + mpaths.Count + " " + mclock.Elapsed.TotalMilliseconds.ToString("0.0") + " ms");
                    }
                    else Out("medir: " + left.MeasureFind(Path.Combine(left.CurrentPath, arg)));
                    next();
                    return true;
                case "foco":
                    // o estado de foco e seleção do painel esquerdo, com um rótulo
                    Out("foco: " + arg + ": " + left.List.FocusState());
                    next();
                    return true;
                case "abrir":
                    // o painel esquerdo vai para a pasta e o próximo passo segue já, com a listagem em andamento
                    left.Navigate(arg);
                    next();
                    return true;
                case "falharordenar":
                    // a próxima ordenação fora da thread da interface lança (o caminho de erro do SortDone)
                    FileList.FailNextSort = true;
                    next();
                    return true;
                case "censo":
                    {
                        // o que uma lista ocupa: o censo das estruturas e a memória gerenciada antes e depois de soltá-la
                        string census = left.List.Model.Census();
                        long with = GC.GetTotalMemory(true);
                        var proc = System.Diagnostics.Process.GetCurrentProcess();
                        long priv = proc.PrivateMemorySize64, ws = proc.WorkingSet64;
                        left.List.Model.Replace(ListModel.Prepare(null, left.List.Model.Key, left.List.Model.Ascending, false));
                        left.List.Reload();
                        long without = GC.GetTotalMemory(true);
                        Out("censo: " + census);
                        Out("censo: memória gerenciada depois de GC " + (with / 1048576.0).ToString("0.0") + " MB; sem a lista do painel esquerdo " +
                            (without / 1048576.0).ToString("0.0") + " MB; a lista: " + ((with - without) / 1048576.0).ToString("0.0") +
                            " MB; processo (depois do GC forçado) particular " + (priv / 1048576.0).ToString("0.0") + " MB, conjunto de trabalho " + (ws / 1048576.0).ToString("0.0") + " MB");
                        next();
                        return true;
                    }
                case "conferir":
                    // a seleção bate com o padrão? (quantos selecionados casam, quantos não, quantos casam na lista)
                    var pat = new System.Text.RegularExpressions.Regex("^" + System.Text.RegularExpressions.Regex.Escape(arg).Replace("\\*", ".*").Replace("\\?", ".") + "$",
                        System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                    IList<Item> chosen = left.Selection;
                    int hit = 0, miss = 0, all = 0;
                    foreach (Item it in chosen) if (pat.IsMatch(it.Name ?? "")) hit++; else miss++;
                    for (int k = 0; k < left.List.Model.Count; k++) if (pat.IsMatch(left.List.Model[k].Name ?? "")) all++;
                    Item fo = left.List.FocusedItemOrNull;
                    Out("conferir: " + arg + "; " + chosen.Count + " selecionados, " + hit + " casam, " + miss + " não; " + all + " casam na lista de " +
                        left.List.Model.Count + "; foco " + (fo != null ? fo.Name : "-"));
                    next();
                    return true;
                case "selecionar":
                    // troca a seleção do painel esquerdo (para enfileirar outra cópia com copy&)
                    var selClock = System.Diagnostics.Stopwatch.StartNew();
                    left.List.SelectMatching(arg);
                    double selTook = selClock.Elapsed.TotalMilliseconds;
                    Out("selecionar: " + arg + "; " + left.List.SelectedCount + " selecionados; " + selTook.ToString("0") + " ms");
                    next();
                    return true;
                case "reentrar":
                    {
                        // arma a reentrância para a próxima marcação em fatias: depois da primeira linha marcada, de dentro
                        // da fatia, ou troca a seleção por outro padrão ou ("terminar") pede o fim da marcação
                        FileList reList = left.List;
                        string rePattern = arg;
                        reList.SliceHook = delegate
                        {
                            reList.SliceHook = null;
                            if (rePattern == "terminar") Out("reentrar: de dentro da fatia: " + reList.FocusState());
                            else reList.SelectMatching(rePattern);
                        };
                        next();
                        return true;
                    }
                case "marcacao":
                    {
                        // espera a marcação em fatias terminar sozinha e compara o que o controle tem com o que a lista informa
                        var markClock = System.Diagnostics.Stopwatch.StartNew();
                        int logical = left.List.SelectedCount;
                        var poll = new Timer { Interval = 15 };
                        poll.Tick += delegate
                        {
                            if (left.List.MarkingPending && markClock.ElapsedMilliseconds < 20000) return;
                            poll.Dispose();
                            Out("marcacao: " + (left.List.MarkingPending ? "NÃO terminou" : "terminou") + " em " + markClock.ElapsedMilliseconds +
                                " ms; antes " + logical + " selecionados (como vai ficar); agora " + left.List.FocusState() +
                                "; painel: " + left.StatusTextForTest);
                            next();
                        };
                        poll.Start();
                        return true;
                    }
                case "aguardar":
                    int ms;
                    if (!int.TryParse(arg, out ms) || ms < 1) { Fail("aguardar:<ms> espera um número: " + arg); Finish(); return true; }
                    After(ms, next);
                    return true;
                case "usar":
                    {
                        // o primeiro sinal de uso (uma tecla Shift de verdade na fila de mensagens) e a espera pedida:
                        // mede quanto a carga antecipada do menu do Windows adianta até o menu ser pedido
                        int lead;
                        if (!int.TryParse(arg, out lead) || lead < 0) { Fail("usar:<ms> espera um número: " + arg); Finish(); return true; }
                        PostMessageW(left.List.Handle, 0x100 /*WM_KEYDOWN*/, (UIntPtr)0x10u, IntPtr.Zero);
                        PostMessageW(left.List.Handle, 0x101 /*WM_KEYUP*/, (UIntPtr)0x10u, new IntPtr(unchecked((int)0xC0000001)));
                        After(Math.Max(1, lead), next);
                        return true;
                    }
                case "travar":
                    // prende a thread da interface de propósito: o vigia da meta M2 tem de registrar
                    int block;
                    if (!int.TryParse(arg, out block) || block < 1) { Fail("travar:<ms> espera um número: " + arg); Finish(); return true; }
                    System.Threading.Thread.Sleep(block);
                    After(300, delegate { Out("travar: " + block + " ms"); next(); });
                    return true;
                case "filatexto":
                    _form.Queue.RefreshNow();
                    Out("filatexto: " + _form.Queue.RowCount + " linhas" + (_form.Queue.RowCount > 0 ? "\n" + _form.Queue.Describe() : ""));
                    next();
                    return true;
                case "fila":
                    QueueButton(arg);
                    next();
                    return true;
                case "fechar":
                    CloseWindow(arg, next);
                    return true;
                case "copiapresa":
                    StuckCopy(arg, next);
                    return true;
                case "fecharpresa":
                    CloseStuck(arg);
                    return true;
                case "sessao":
                    SessionEnd(arg, next);
                    return true;
                case "menuprobe":
                    int count;
                    List<string> verbs;
                    string probed = left.Selection.Count > 0 ? left.Selection.Count + " selecionados" : "fundo de " + left.CurrentPath;
                    // o tempo é o de montar o menu com as extensões desta máquina: o que o botão direito espera antes de aparecer
                    var menuClock = System.Diagnostics.Stopwatch.StartNew();
                    bool menuBuilt = left.ProbeMenu(out count, out verbs);
                    long menuMs = menuClock.ElapsedMilliseconds;
                    if (menuBuilt)
                        Out("menuprobe: " + menuMs + " ms; " + count + " itens; verbos: " + string.Join(", ", verbs) + " (" + probed + ")");
                    else
                    {
                        ExitCode = 1;
                        Out("menuprobe: o menu não pôde ser montado (" + probed + ")");
                    }
                    next();
                    return true;
                case "menu":
                    ShowMenu(arg, next);
                    return true;
                case "menuverb":
                    ChooseFromMenu(arg, next);
                    return true;
                case "resolve":
                case "retry":
                    Decide(name == "retry" ? null : arg, next);
                    return true;
                case "detailshot":
                    DetailShot(arg, next);
                    return true;
                case "optionsshot":
                    OptionsShot(arg, next);
                    return true;
                case "opcoes":
                    ProgramOptions(arg, next);
                    return true;
                case "segundoplano":
                    Background(arg, next);
                    return true;
                case "admin":
                    AdminRetry(arg, next);
                    return true;
                case "tabelafontes":
                    {
                        // criar uma fonte pelo nome é o que carrega a tabela: rápido só se ela já estava carregada
                        var fontClock = System.Diagnostics.Stopwatch.StartNew();
                        using (var probe = new Font("Segoe UI", 9f)) { }
                        long fontMs = fontClock.ElapsedMilliseconds;
                        Out("tabelafontes: " + (fontMs >= 200 ? "NÃO estava carregada (carregou agora em " + fontMs + " ms)" : "já estava carregada (" + fontMs + " ms)"));
                        next();
                        return true;
                    }
                case "zipcancel":
                    ZipCancel(arg, next);
                    return true;
                case "lote":
                    BatchRenameShot(arg, next);
                    return true;
                case "comparar":
                    CompareRun(arg, next);
                    return true;
                case "compsel":
                    // seleciona, em cada painel, os diferentes e os que só existem ali
                    Commands.SelectDifferent(_form);
                    Out("compsel: " + _form.StatusText + "\n  esquerda: " + string.Join("; ", NamesOf(_form.LeftPane.Selection)) +
                        "\n  direita: " + string.Join("; ", NamesOf(_form.RightPane.Selection)));
                    next();
                    return true;
                case "compver":
                    // a comparação como está agora (depois de uma tecla, de uma releitura), sem comparar de novo
                    Out("compver: " + (Commands.CompareRunning ? "rodando; " : "") + _form.StatusText + "\n  painel esquerdo: " + _form.LeftPane.StatusTextForTest +
                        "\n  painel direito: " + _form.RightPane.StatusTextForTest + "\n" + Commands.DescribeCompare(_form));
                    next();
                    return true;
                case "compfim":
                    Commands.EndCompare(_form, FolderCompare.TextEnded);
                    Out("compfim: " + _form.StatusText + "; " + Commands.DescribeCompare(_form) + "; painel esquerdo: " + _form.LeftPane.StatusTextForTest);
                    next();
                    return true;
                case "buscalenta":
                    {
                        // espera por pasta, para uma foto pegar os resultados chegando (0 desliga)
                        int slow;
                        if (!int.TryParse(arg, out slow) || slow < 0) { Fail("buscalenta:<ms> espera um número: " + arg); Finish(); return true; }
                        Pane.SearchDelayMsForTest = slow;
                        Out("buscalenta: " + slow + " ms por pasta");
                        next();
                        return true;
                    }
                case "buscar&":
                    // começa a busca no painel esquerdo e segue sem esperar
                    left.StartSearch(arg);
                    Out("buscar&: " + (left.Searching ? "começou" : "não começou") + "; " + SearchState(left));
                    next();
                    return true;
                case "buscar":
                    {
                        // busca no painel esquerdo e espera terminar
                        var clock = System.Diagnostics.Stopwatch.StartNew();
                        left.StartSearch(arg);
                        var poll = new Timer { Interval = 15 };
                        poll.Tick += delegate
                        {
                            if (left.Searching && clock.ElapsedMilliseconds < CommandTimeoutMs) return;
                            poll.Dispose();
                            Out("buscar: " + arg + "; " + clock.ElapsedMilliseconds + " ms; " + SearchState(left) + SearchRows(left));
                            next();
                        };
                        poll.Start();
                        return true;
                    }
                case "buscaver":
                    Out("buscaver: " + SearchState(left) + SearchRows(left));
                    next();
                    return true;
                case "buscacaixa":
                    left.BeginSearch();
                    After(200, delegate { Out("buscacaixa: " + SearchState(left) + "; foco em " + Describe(Focused())); next(); });
                    return true;
                case "buscacancelar":
                    left.CancelSearch();
                    After(300, delegate { Out("buscacancelar: " + SearchState(left)); next(); });
                    return true;
                case "buscafechar":
                    left.CloseSearch();
                    WaitLoaded(left, delegate { Out("buscafechar: " + SearchState(left) + "; pasta " + left.CurrentPath + "; " + left.List.Model.Count + " itens"); next(); });
                    return true;
                case "buscalocal":
                    Commands.ShowInFolder(_form);
                    WaitLoaded(left, delegate
                    {
                        Out("buscalocal: " + SearchState(left) + "; pasta " + left.CurrentPath + "; selecionados: " + string.Join("; ", NamesOf(left.Selection)) +
                            "; barra de estado: " + _form.StatusText);
                        next();
                    });
                    return true;
                case "favlista":
                    Out("favlista: " + Commands.Favorites.Count + " favoritos" + (Commands.Favorites.Count > 0 ? ": " + string.Join(" | ", Commands.Favorites) : "") +
                        "; barra de estado: " + _form.StatusText);
                    next();
                    return true;
                case "barramenu":
                    BarMenu(arg, next);
                    return true;
                case "abas":
                    Out("abas: esquerda: " + _form.LeftTabs.Describe() + "\n      direita: " + _form.RightTabs.Describe() + "\n      ativo: " + (_form.Active == _form.LeftPane ? "esquerdo" : "direito"));
                    next();
                    return true;
                case "aba":
                    Tabs(arg, next);
                    return true;
                case "ejetarver":
                    Out("ejetarver: " + _form.EjectForTest.Describe() + "; barra de estado: " + _form.StatusText);
                    next();
                    return true;
                case "ejetar":
                    {
                        // ejetar:<pergunta|falhou|removida>: o que o Windows diria da unidade da pasta do painel esquerdo,
                        // entregue ao mesmo código que trata o aviso de verdade (a unidade não é removida)
                        string vol = EjectRules.VolumeRoot(left.CurrentPath) ?? EjectRules.VolumeRoot(_form.RightPane.CurrentPath);
                        EjectGuard guard = _form.EjectForTest;
                        if (vol == null || guard == null) { ExitCode = 1; Out("ejetar: nenhum painel numa unidade"); next(); return true; }
                        var took = System.Diagnostics.Stopwatch.StartNew();
                        string what;
                        if (arg == "pergunta") what = guard.Query(vol) ? "aceita" : "recusada";
                        else if (arg == "falhou") { guard.Kept(vol, true); what = "a remoção falhou"; }
                        else if (arg == "removida") { guard.Removed(vol); what = "removida"; }
                        else { ExitCode = 1; Out("ejetar: pergunta, falhou ou removida: " + arg); next(); return true; }
                        long tookMs = took.ElapsedMilliseconds;
                        After(700, delegate
                        {
                            Out("ejetar: " + arg + " (" + vol + "): " + what + " em " + tookMs + " ms; " + guard.Describe() + "\n  esquerda: " + _form.LeftTabs.Describe() +
                                "; carregando=" + left.IsLoading + "; buscando=" + left.Searching + "\n  direita: " + _form.RightTabs.Describe() + "\n  barra de estado: " + _form.StatusText);
                            next();
                        });
                        return true;
                    }
                case "modo":
                    {
                        string[] parts = arg.Split(':');
                        bool right = parts.Length > 1 && parts[1] == "d";
                        ViewMode mode;
                        if (parts[0] == "grande") mode = ViewMode.Large;
                        else if (parts[0] == "medio") mode = ViewMode.Medium;
                        else if (parts[0] == "detalhes") mode = ViewMode.Details;
                        else { Fail("modo:<grande|medio|detalhes>[:d]: " + arg); Finish(); return true; }
                        Pane pane = right ? _form.RightPane : left;
                        _form.SetActive(pane);
                        _form.SetView(mode);
                        _form.SetActive(left);
                        After(300, delegate { Out("modo: " + pane.List.ThumbState()); next(); });
                        return true;
                    }
                case "miniaturas":
                    {
                        Pane pane = arg == "d" ? _form.RightPane : left;
                        var clock = System.Diagnostics.Stopwatch.StartNew();
                        var poll = new Timer { Interval = PollMs };
                        int calm = 0;
                        poll.Tick += delegate
                        {
                            // a fila vazia por algumas batidas seguidas: a pintura que pede as miniaturas já passou
                            calm = pane.List.ThumbsIdle ? calm + 1 : 0;
                            if (calm < 6 && clock.ElapsedMilliseconds < 40000) return;
                            poll.Dispose();
                            Out("miniaturas: " + (calm < 6 ? "A FILA NÃO ESVAZIOU; " : "") + clock.ElapsedMilliseconds + " ms; " + pane.List.ThumbState());
                            next();
                        };
                        poll.Start();
                        return true;
                    }
                case "clicar":
                    {
                        bool onLabel = arg.EndsWith(":nome", StringComparison.Ordinal);
                        string who = onLabel ? arg.Substring(0, arg.Length - 5) : arg;
                        Point at = left.List.TilePoint(who, onLabel);
                        if (at.IsEmpty) { ExitCode = 1; Out("clicar: " + who + " não está na tela em modo de ícones"); next(); return true; }
                        IntPtr where = new IntPtr((at.Y << 16) | (at.X & 0xFFFF));
                        SendMessageW(left.List.Handle, 0x201 /*WM_LBUTTONDOWN*/, (UIntPtr)1u, where);
                        SendMessageW(left.List.Handle, 0x202 /*WM_LBUTTONUP*/, UIntPtr.Zero, where);
                        After(200, delegate { Out("clicar: " + arg + " em " + at + "; " + left.List.FocusState()); next(); });
                        return true;
                    }
                case "medirrolagem":
                    {
                        // medirrolagem:<passos>[:pagina|acima|linha|roda|tecla[:<intervalo em ms>]]: cada passo é uma página pela barra
                        // (o padrão; acima: uma página para cima), uma linha pela barra, um dente da roda do mouse ou a tecla Page Down
                        int pages;
                        string[] rollParts = arg.Split(':');
                        string how = rollParts.Length > 1 ? rollParts[1] : "pagina";
                        int every = 15;
                        if (!int.TryParse(rollParts[0], out pages) || pages < 1 || (rollParts.Length > 2 && (!int.TryParse(rollParts[2], out every) || every < 1)) ||
                            (how != "pagina" && how != "acima" && how != "linha" && how != "roda" && how != "tecla"))
                        { Fail("medirrolagem:<passos>[:pagina|acima|linha|roda|tecla[:<ms>]]: " + arg); Finish(); return true; }
                        var times = new List<double>();
                        var firstSteps = new System.Text.StringBuilder();
                        var step = new Timer { Interval = every };
                        step.Tick += delegate
                        {
                            var one = System.Diagnostics.Stopwatch.StartNew();
                            if (how == "roda") SendMessageW(left.List.Handle, 0x20A /*WM_MOUSEWHEEL*/, (UIntPtr)unchecked((uint)(-120 << 16)), IntPtr.Zero);
                            else if (how == "tecla") SendMessageW(left.List.Handle, 0x100 /*WM_KEYDOWN*/, (UIntPtr)0x22u /*VK_NEXT*/, new IntPtr(1));
                            else SendMessageW(left.List.Handle, 0x115 /*WM_VSCROLL*/, (UIntPtr)(how == "linha" ? 1u /*SB_LINEDOWN*/ : how == "acima" ? 2u /*SB_PAGEUP*/ : 3u /*SB_PAGEDOWN*/), IntPtr.Zero);
                            double scrollMs = one.Elapsed.TotalMilliseconds;
                            left.List.Update();
                            times.Add(one.Elapsed.TotalMilliseconds);
                            // os primeiros passos, um a um: rolar (a mensagem) e pintar, em separado
                            if (times.Count <= 5) firstSteps.Append(times.Count == 1 ? "" : ", ").Append(scrollMs.ToString("0.0")).Append(" + ").Append((one.Elapsed.TotalMilliseconds - scrollMs).ToString("0.0"));
                            if (times.Count < pages) return;
                            step.Dispose();
                            Out("medirrolagem: os 5 primeiros passos (rolar + pintar, ms): " + firstSteps + "; a primeira linha à vista ficou sendo a " + left.List.TopRow);
                            times.Sort();
                            double sum = 0;
                            foreach (double t in times) sum += t;
                            Out("medirrolagem: " + pages + " passos (" + how + ", a cada " + every + " ms); por passo (rolar e pintar): média " + (sum / times.Count).ToString("0.0") + " ms, mediana " +
                                times[times.Count / 2].ToString("0.0") + " ms, pior " + times[times.Count - 1].ToString("0.0") + " ms; " + left.List.ThumbState());
                            next();
                        };
                        step.Start();
                        return true;
                    }
                case "miniatura":
                    Out("miniatura: " + arg + ": " + left.List.ThumbOf(arg));
                    next();
                    return true;
                case "miniaturalenta":
                    {
                        int cut = arg.LastIndexOf(':');
                        int slowMs;
                        if (cut <= 0 || !int.TryParse(arg.Substring(cut + 1), out slowMs)) { Fail("miniaturalenta:<nome>:<ms>: " + arg); Finish(); return true; }
                        PathGrid.Shell.ThumbShell.SlowName = arg.Substring(0, cut);
                        PathGrid.Shell.ThumbShell.SlowMs = slowMs;
                        Out("miniaturalenta: " + arg.Substring(0, cut) + " leva " + slowMs + " ms");
                        next();
                        return true;
                    }
                case "favmenu":
                case "favabrir":
                case "favremover":
                    Favorites(name, arg, next);
                    return true;
            }
            return false;
        }

        // ------------------------------------------------------------ abas

        // aba:<e|d>:<ação>[:<argumentos>] (ver o comentário do começo). Depois da ação espera a aba da frente desse lado
        // terminar de listar e escreve as abas do lado e a pasta da frente.
        static void Tabs(string arg, Action next)
        {
            string[] parts = arg.Split(new[] { ':' }, 3);
            if (parts.Length < 2 || (parts[0] != "e" && parts[0] != "d")) { ExitCode = 1; Out("aba: espera <e|d>:<ação>: " + arg); next(); return; }
            bool leftSide = parts[0] == "e";
            PaneHost host = leftSide ? _form.LeftTabs : _form.RightTabs;
            string action = parts[1], rest = parts.Length > 2 ? parts[2] : null;
            _form.SetActive(host.Current);
            host.Current.List.Focus();
            int n = host.ActiveIndex, m = -1;
            bool ok = true;
            string note = "";
            Action<string> done = delegate(string extra)
            {
                // a aba da frente pode estar listando (aba nova, reaberta ou que veio para a frente pela primeira vez)
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var poll = new Timer { Interval = PollMs };
                poll.Tick += delegate
                {
                    Pane cur = host.Current;
                    if (cur.IsLoading && clock.ElapsedMilliseconds < TimeoutMs) return;
                    poll.Dispose();
                    // os roteiros de antes esperam os dois lados pelo aviso de "listou": o da frente já listou
                    if (leftSide) _leftLoaded = true; else _rightLoaded = true;
                    Out("aba: " + arg + (ok ? "" : " (recusada)") + extra + "; " + (leftSide ? "esquerda: " : "direita: ") + host.Describe() +
                        "; pasta=" + (cur.CurrentPath.Length == 0 ? "Este Computador" : cur.CurrentPath) + "; itens=" + cur.List.Model.Count +
                        "; selecionados=" + cur.List.SelectedCount + "; foco " + (cur.List.Focused ? "na lista" : "fora da lista") +
                        (cur.InSearch ? "; busca: " + cur.SearchLineForTest : "") + "; barra de estado: " + _form.StatusText);
                    next();
                };
                poll.Start();
            };
            if (rest != null && action != "nova" && action != "tecla" && action != "menu" && action != "arquivos")
            {
                string[] nums = rest.Split(':');
                if (!int.TryParse(nums[0], out n)) { ExitCode = 1; Out("aba: número inválido: " + arg); next(); return; }
                n--;
                if (nums.Length > 1 && int.TryParse(nums[1], out m)) m--;
            }
            switch (action)
            {
                case "nova": ok = rest == null ? host.NewTab() : host.NewTab(rest); break;
                case "fechar": ok = host.CloseTab(n); break;
                case "outras": ok = host.CloseOthers(n); break;
                case "duplicar": ok = host.Duplicate(n); break;
                case "reabrir": ok = host.Reopen(); break;
                case "ir": ok = host.SelectTab(n); break;
                case "prox": ok = host.Step(1); break;
                case "ant": ok = host.Step(-1); break;
                case "mover": ok = host.MoveTab(n, m); break;
                case "perdercaptura":
                    {
                        // a aba n é arrastada até o outro painel e a captura do mouse se perde (como num Alt+Tab), sem soltar
                        PaneHost other = leftSide ? _form.RightTabs : _form.LeftTabs;
                        if (n < 0 || n >= host.Count || !host.Strip.Visible) { ok = false; break; }
                        Rectangle from = host.Strip.TabBounds(n);
                        var a = new Point(from.X + from.Width / 2, from.Y + from.Height / 2);
                        Point z = host.Strip.PointToClient(other.PointToScreen(new Point(other.Width / 2, other.Height / 2)));
                        int mine = host.Count, theirs = other.Count;
                        Mouse(host.Strip, "OnMouseDown", MouseButtons.Left, a);
                        for (int k = 1; k <= 10; k++)
                            Mouse(host.Strip, "OnMouseMove", MouseButtons.Left, new Point(a.X + (z.X - a.X) * k / 10, a.Y + (z.Y - a.Y) * k / 10));
                        note = "; marca antes: lugar " + (other.TabDrop + 1);
                        typeof(Control).GetMethod("OnMouseCaptureChanged", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(host.Strip, new object[] { EventArgs.Empty });
                        After(150, delegate
                        {
                            // um movimento solto depois (sem botão) não pode retomar o arrasto
                            Mouse(host.Strip, "OnMouseMove", MouseButtons.None, a);
                            ok = other.TabDrop < 0 && host.Count == mine && other.Count == theirs;
                            if (!ok) ExitCode = 1;
                            done(note + "; marca depois: " + (other.TabDrop < 0 ? "nenhuma" : "lugar " + (other.TabDrop + 1)) + "; cursor " + host.Strip.Cursor);
                        });
                    }
                    return;
                case "paraoutro":
                    {
                        // paraoutro:<n>[:<lugar>]: arrasta a aba n, com o mouse, até a faixa do outro painel (lugar: sobre
                        // qual aba de lá soltar; sem ele, no meio do painel) e solta
                        PaneHost other = leftSide ? _form.RightTabs : _form.LeftTabs;
                        if (n < 0 || n >= host.Count || !host.Strip.Visible) { ok = false; break; }
                        Rectangle from = host.Strip.TabBounds(n);
                        var a = new Point(from.X + from.Width / 2, from.Y + from.Height / 2);
                        Point target = other.Strip.Visible && m >= 0 && m < other.Count
                            ? other.Strip.PointToScreen(new Point(other.Strip.TabBounds(m).X + 3, other.Strip.Height / 2))
                            : other.PointToScreen(new Point(other.Width / 2, other.Height / 2));
                        Point z = host.Strip.PointToClient(target);
                        int before = other.Count;
                        Mouse(host.Strip, "OnMouseDown", MouseButtons.Left, a);
                        for (int k = 1; k <= 10; k++)
                            Mouse(host.Strip, "OnMouseMove", MouseButtons.Left, new Point(a.X + (z.X - a.X) * k / 10, a.Y + (z.Y - a.Y) * k / 10));
                        note = "; marca no outro painel durante o arrasto: lugar " + (other.TabDrop + 1);
                        string[] pp = (rest ?? "").Split(':');
                        Action drop = delegate
                        {
                            Mouse(host.Strip, "OnMouseUp", MouseButtons.Left, z);
                            ok = other.Count == before + 1;
                            if (!ok) ExitCode = 1;
                            note += "; outro painel: " + other.Describe();
                            After(150, delegate { done(note); });
                        };
                        // paraoutro:<n>:<lugar>:<png>: foto com a aba ainda no ar, antes de soltar
                        if (pp.Length > 2) After(200, delegate { SaveShot(_form, pp[2], delegate(string e) { note += "; foto: " + (e ?? pp[2]); drop(); }); });
                        else drop();
                    }
                    return;
                case "arquivos":
                    {
                        // arquivos:<n>[:ctrl|:shift][:soltar][:<png>]: a seleção do painel esquerdo arrastada sobre a aba n deste
                        // lado. Sem soltar, fica parada 900 ms (a aba deve vir para a frente); com soltar, solta na hora.
                        string[] ap = (rest ?? "").Split(':');
                        int tab;
                        if (!int.TryParse(ap[0], out tab) || !host.Strip.Visible || tab < 1 || tab > host.Count) { ExitCode = 1; Out("aba: arquivos espera <n> de uma faixa à vista: " + arg); next(); return; }
                        tab--;
                        int keys = 1;
                        bool drop = false;
                        string png = null;
                        for (int k = 1; k < ap.Length; k++)
                        {
                            if (ap[k] == "ctrl") keys |= 8;
                            else if (ap[k] == "shift") keys |= 4;
                            else if (ap[k] == "soltar") drop = true;
                            else png = string.Join(":", ap, k, ap.Length - k);
                            if (png != null) break;
                        }
                        var paths = new List<string>();
                        foreach (Item it in _form.LeftPane.Selection) paths.Add(it.Path);
                        Rectangle r = host.Strip.TabBounds(tab);
                        Point screen = host.Strip.PointToScreen(new Point(r.X + r.Width / 2, r.Y + r.Height / 2));
                        IDataObject data = PathGrid.Shell.ClipboardFiles.ForDrag(paths);
                        Func<DragEventArgs> make = delegate { return new DragEventArgs(data, keys, screen.X, screen.Y, DragDropEffects.Copy | DragDropEffects.Move, DragDropEffects.None); };
                        DragEventArgs over = make();
                        Drag(host.Strip, "OnDragEnter", make());
                        Drag(host.Strip, "OnDragOver", over);
                        string head = "; " + paths.Count + " itens sobre a aba " + (tab + 1) + ": efeito=" + over.Effect;
                        if (drop)
                        {
                            Job beforeDrop = Commands.LastJob;
                            Commands.LastMessage = null;
                            DragEventArgs de = make();
                            Drag(host.Strip, "OnDragDrop", de);
                            WaitSettled(System.Diagnostics.Stopwatch.StartNew(), delegate
                            {
                                string what = Commands.LastJob == beforeDrop ? "nenhum trabalho" + (Commands.LastMessage != null ? " (" + Commands.LastMessage + ")" : "")
                                    : Commands.LastJob.Spec.Kind + " para " + Commands.LastJob.Spec.DestDir + ": " + Commands.LastJob.Snapshot().State + " copiados=" + Commands.LastJob.Snapshot().Copied;
                                done(head + "; solto: " + what);
                            });
                            return;
                        }
                        Action finish = delegate
                        {
                            DragEventArgs again = make();
                            Drag(host.Strip, "OnDragOver", again);
                            head += "; depois de parado: aba da frente=" + (host.ActiveIndex + 1) + ", efeito=" + again.Effect;
                            typeof(Control).GetMethod("OnDragLeave", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(host.Strip, new object[] { EventArgs.Empty });
                            done(head);
                        };
                        if (png != null)
                            After(250, delegate { SaveShot(_form, png, delegate(string e) { head += "; foto: " + (e ?? png); After(700, finish); }); });
                        else After(950, finish);
                    }
                    return;
                case "tecla": note = " " + PressKey(rest ?? ""); break;
                case "meio":
                case "x":
                    {
                        if (!host.Strip.Visible || n < 0 || n >= host.Count) { ok = false; break; }
                        Rectangle r = host.Strip.TabBounds(n);
                        // o X fica à direita da aba, só na da frente ou sob o cursor: o mouse passa por ela antes
                        Point at = action == "x" ? new Point(r.Right - Theme.S(14), r.Y + r.Height / 2) : new Point(r.X + r.Width / 2, r.Y + r.Height / 2);
                        MouseButtons b = action == "x" ? MouseButtons.Left : MouseButtons.Middle;
                        Mouse(host.Strip, "OnMouseMove", MouseButtons.None, at);
                        Mouse(host.Strip, "OnMouseDown", b, at);
                        Mouse(host.Strip, "OnMouseUp", b, at);
                    }
                    break;
                case "arrastar":
                    {
                        if (!host.Strip.Visible || n < 0 || n >= host.Count || m < 0 || m >= host.Count) { ok = false; break; }
                        Rectangle from = host.Strip.TabBounds(n), to = host.Strip.TabBounds(m);
                        var a = new Point(from.X + from.Width / 2, from.Y + from.Height / 2);
                        // um pouco além do meio da aba de destino, do lado para onde se arrasta
                        var z = new Point(to.X + to.Width / 2 + (m > n ? 4 : -4), a.Y);
                        Mouse(host.Strip, "OnMouseDown", MouseButtons.Left, a);
                        int steps = Math.Max(4, Math.Abs(z.X - a.X) / 8);
                        for (int k = 1; k <= steps; k++)
                            Mouse(host.Strip, "OnMouseMove", MouseButtons.Left, new Point(a.X + (z.X - a.X) * k / steps, a.Y));
                        Mouse(host.Strip, "OnMouseUp", MouseButtons.Left, z);
                    }
                    break;
                case "menu":
                    {
                        string[] mp = (rest ?? "").Split(new[] { ':' }, 2);
                        int tab;
                        if (mp.Length < 2 || !int.TryParse(mp[0], out tab)) { ExitCode = 1; Out("aba: menu espera <n>:<png>: " + arg); next(); return; }
                        tab--;
                        Point screen = host.Strip.Visible && tab >= 0 && tab < host.Count
                            ? host.Strip.PointToScreen(new Point(host.Strip.TabBounds(tab).X + Theme.S(20), host.Strip.Height - 2))
                            : host.PointToScreen(new Point(Theme.S(20), Theme.S(20)));
                        ContextMenuStrip menu = _form.OpenTabMenu(host, host.Strip.Visible ? tab : -1, screen);
                        var items = new List<string>();
                        foreach (ToolStripItem it in menu.Items)
                            if (it is ToolStripMenuItem) items.Add(it.Text + (it.Enabled ? "" : " (apagado)"));
                        After(PaintDelayMs, delegate
                        {
                            string shot = CaptureNative(menu.Handle, Path.GetFullPath(mp[1]));
                            menu.Close();
                            done("; menu: " + string.Join(" | ", items) + "; " + shot);
                        });
                    }
                    return;
                default:
                    ExitCode = 1;
                    Out("aba: ação desconhecida: " + arg);
                    next();
                    return;
            }
            if (!ok) ExitCode = 1;
            // a troca de aba e a tecla terminam de mexer no foco depois de voltar daqui
            After(action == "tecla" ? 500 : 150, delegate { done(note); });
        }

        static void Drag(Control c, string method, DragEventArgs e)
        {
            typeof(Control).GetMethod(method, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(c, new object[] { e });
        }

        static void Mouse(Control c, string method, MouseButtons button, Point at)
        {
            typeof(Control).GetMethod(method, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                .Invoke(c, new object[] { new MouseEventArgs(button, 1, at.X, at.Y, 0) });
        }

        // ------------------------------------------------------------ favoritos

        // favmenu:<png> abre o menu pelo clique do botão Favoritos, tira a foto e fecha sem escolher. favabrir:<n> escolhe
        // o n-ésimo favorito (1 = o primeiro) pelo clique do item e espera o painel ativo listar. favremover:<n>[:<png>]
        // solta o botão direito sobre o n-ésimo, fotografa o menu "Remover dos favoritos" e escolhe.
        // barramenu:<classificar|visualizar|mais>:<n>[:<png>] abre o menu pelo clique do botão, lista os itens, tira a foto
        // (se pedida) e escolhe o item n (0 fecha sem escolher).
        static void BarMenu(string arg, Action next)
        {
            string[] parts = arg.Split(new[] { ':' }, 3);
            int n = 0;
            PButton b = parts[0] == "classificar" ? _form.SortButton : parts[0] == "visualizar" ? _form.ViewButton : parts[0] == "mais" ? _form.MoreButton : null;
            if (b == null || parts.Length < 2 || !int.TryParse(parts[1], out n)) { ExitCode = 1; Out("barramenu: espera <classificar|visualizar|mais>:<n>[:<png>]: " + arg); next(); return; }
            string png = parts.Length > 2 ? Path.GetFullPath(parts[2]) : null;
            typeof(Control).GetMethod("OnClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                .Invoke(b, new object[] { EventArgs.Empty });
            After(PaintDelayMs, delegate
            {
                ToolStripDropDown menu = null;
                foreach (Control c in OwnDropDowns()) { menu = (ToolStripDropDown)c; break; }
                if (menu == null) { ExitCode = 1; Out("barramenu: o menu não abriu"); next(); return; }
                var names = new List<string>();
                var items = new List<ToolStripItem>();
                foreach (ToolStripItem it in menu.Items)
                    if (!(it is ToolStripSeparator)) { names.Add(it.Text.Trim() + (it.Enabled ? "" : " (desligado)")); items.Add(it); }
                string shot = png != null ? "; " + CaptureNative(menu.Handle, png) : "";
                if (n > items.Count) { ExitCode = 1; Out("barramenu: não há o item " + n); menu.Close(); next(); return; }
                string chosen = n > 0 ? items[n - 1].Text.Trim() : "nenhum";
                if (n > 0) items[n - 1].PerformClick();
                menu.Close();
                After(600, delegate
                {
                    Pane act = _form.Active;
                    string first = act.List.Items.Count > 0 ? act.List.Items[0].Text : "";
                    Out("barramenu " + parts[0] + ": " + string.Join(", ", names) + shot + "; escolhido: " + chosen + "; selecionados " + act.Selection.Count +
                        " de " + act.List.Items.Count + "; ordem " + act.List.CurrentKey + (act.List.CurrentAscending ? " crescente" : " decrescente") +
                        "; estado: " + _form.StatusText);
                    next();
                });
            });
        }

        // comparar[:conteudo][,horas]: compara a pasta do painel esquerdo com a do direito (o mesmo caminho de Shift+F2),
        // com as opções pedidas, espera terminar e escreve o resumo, a linha de estado de cada painel e a marca de cada item.
        static void CompareRun(string arg, Action next)
        {
            bool content = false, hours = false;
            foreach (string o in (arg ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (o == "conteudo") content = true;
                else if (o == "horas") hours = true;
                else { ExitCode = 1; Out("comparar: opção desconhecida (conteudo, horas): " + o); next(); return; }
            }
            Commands.SetCompareOptionsForTest(content, hours);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            Commands.CompareFolders(_form);
            var poll = new Timer { Interval = 15 };
            poll.Tick += delegate
            {
                if (Commands.CompareRunning && clock.ElapsedMilliseconds < CommandTimeoutMs) return;
                poll.Dispose();
                Out("comparar: " + clock.ElapsedMilliseconds + " ms; " + _form.StatusText + "\n  painel esquerdo: " + _form.LeftPane.StatusTextForTest +
                    "\n  painel direito: " + _form.RightPane.StatusTextForTest + "\n" + Commands.DescribeCompare(_form));
                next();
            };
            poll.Start();
        }

        // ------------------------------------------------------------ busca

        static string SearchState(Pane p)
        {
            return (p.InSearch ? (p.Searching ? "buscando" : "resultados na lista") : "sem busca") + "; caixa: " +
                (p.SearchBoxText == null ? "fechada" : "\"" + p.SearchBoxText + "\"") + "; linha da busca: " + (p.SearchLineForTest ?? "-") +
                "; linha do painel: " + p.StatusTextForTest + "; barra de estado: " + _form.StatusText + "; coluna 4: " + p.List.Columns[3].Text +
                "; colunas " + p.List.Columns[0].Width + "+" + p.List.Columns[1].Width + "+" + p.List.Columns[2].Width + "+" + p.List.Columns[3].Width + " em " + p.List.ClientSize.Width + " " + p.List.ScrollDiag();
        }

        // As primeiras linhas da lista de resultados: nome e pasta, com a marca dos selecionados.
        static string SearchRows(Pane p)
        {
            if (!p.InSearch) return "";
            ListModel m = p.List.Model;
            var picked = new HashSet<Item>(p.Selection);
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < m.Count && i < 40; i++)
                sb.Append("\n  ").Append(picked.Contains(m[i]) ? "[x] " : "    ").Append(m[i].Name).Append("  |  ")
                    .Append(SearchRules.RelativeFolder(p.CurrentPath, SearchRules.FolderOf(m[i])));
            if (m.Count > 40) sb.Append("\n  ... e mais " + (m.Count - 40));
            return sb.ToString();
        }

        // Espera o painel terminar a carga pedida agora (ou segue logo se nenhuma começou).
        static void WaitLoaded(Pane p, Action then)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var poll = new Timer { Interval = 15 };
            poll.Tick += delegate
            {
                if (p.IsLoading && clock.ElapsedMilliseconds < CommandTimeoutMs) return;
                poll.Dispose();
                After(150, then);
            };
            poll.Start();
        }

        static List<string> NamesOf(IList<Item> items)
        {
            var names = new List<string>();
            foreach (Item it in items) names.Add(it.Name);
            return names;
        }

        // lote:<png>?<regra;regra;...>: F2 com a seleção esquerda (vários itens) abre o diálogo de renomear em lote; as
        // regras são preenchidas, a prévia é fotografada e o diálogo é cancelado, ou confirmado se houver a regra
        // "aplicar". Regras: find=, replace=, regex, caixa (diferenciar maiúsculas), prefix=, suffix=, num=inicio|fim,
        // start=, step=, digits=, case=lower|upper|words|first, ext. Escreve o resumo, as linhas da prévia e, depois de
        // aplicar, a linha de estado e os nomes do painel. <png> vazio: sem foto.
        static void BatchRenameShot(string arg, Action next)
        {
            int q = arg.IndexOf('?');
            string png = q == 0 ? null : Path.GetFullPath(q < 0 ? arg : arg.Substring(0, q));
            var o = new RenameOptions();
            bool apply = false;
            foreach (string rule in (q < 0 ? "" : arg.Substring(q + 1)).Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = rule.IndexOf('=');
                string key = eq < 0 ? rule : rule.Substring(0, eq), value = eq < 0 ? "" : rule.Substring(eq + 1);
                int n;
                int.TryParse(value, out n);
                switch (key)
                {
                    case "find": o.Find = value; break;
                    case "replace": o.Replace = value; break;
                    case "regex": o.UseRegex = true; break;
                    case "caixa": o.MatchCase = true; break;
                    case "prefix": o.Prefix = value; break;
                    case "suffix": o.Suffix = value; break;
                    case "num": o.Number = value == "inicio" ? RenameNumber.Start : RenameNumber.End; break;
                    case "start": o.NumberStart = n; break;
                    case "step": o.NumberStep = n; break;
                    case "digits": o.NumberDigits = n; break;
                    case "case": o.Case = value == "lower" ? RenameCase.Lower : value == "upper" ? RenameCase.Upper : value == "words" ? RenameCase.Words : RenameCase.First; break;
                    case "ext": o.IncludeExtension = true; break;
                    case "aplicar": apply = true; break;
                    default: ExitCode = 1; Out("lote: regra desconhecida: " + rule); next(); return;
                }
            }
            bool seen = false;
            string pressed = "cancelado";
            Dialogs.Shown = delegate(Form f)
            {
                Dialogs.Shown = null;
                var d = f as BatchRenameForm;
                if (d == null) { f.Close(); return; }
                seen = true;
                d.Fill(o);
                After(PaintDelayMs, delegate
                {
                    Out("lote: " + (png == null ? "sem foto" : SaveNow(d, png)) + "; " + d.Text + "; " + d.Describe());
                    if (!apply) { d.DialogResult = DialogResult.Cancel; return; }
                    bool ok = d.Press();
                    pressed = ok ? "Renomear apertado" : "Renomear DESLIGADO";
                    if (!ok) { ExitCode = 1; d.DialogResult = DialogResult.Cancel; }
                });
            };
            Commands.Rename(_form);   // modal: volta quando o diálogo fecha
            Dialogs.Shown = null;
            if (!seen) { ExitCode = 1; Out("lote: o diálogo não abriu (" + Commands.LastMessage + ")"); next(); return; }
            WaitSettled(System.Diagnostics.Stopwatch.StartNew(), delegate
            {
                Pane left = _form.LeftPane;
                var names = new List<string>();
                for (int k = 0; k < left.List.Model.Count && k < 40; k++) names.Add(left.List.Model[k].Name);
                Out("lote: " + pressed + "; estado: " + _form.StatusText + "; " + left.Selection.Count + " selecionados; painel: " + string.Join(" | ", names));
                next();
            });
        }

        // zipcancel:<manter|remover>[:<png>]: extrai o .zip selecionado, cancela com a extração no meio e responde à
        // pergunta sobre o que já saiu (a foto é da pergunta).
        static void ZipCancel(string arg, Action next)
        {
            string[] parts = arg.Split(new[] { ':' }, 2);
            bool remove = parts[0] == "remover";
            if (!remove && parts[0] != "manter") { ExitCode = 1; Out("zipcancel: espera manter ou remover[:<png>]: " + arg); next(); return; }
            string png = parts.Length > 1 ? Path.GetFullPath(parts[1]) : null;
            Job before = Commands.LastJob;
            Commands.Extract(_form, false);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            bool cancelled = false;
            long doneAtCancel = 0;
            var poll = new Timer { Interval = 15 };
            poll.Tick += delegate
            {
                if (clock.ElapsedMilliseconds > CommandTimeoutMs)
                {
                    poll.Dispose();
                    Fail("zipcancel: tempo esgotado (" + Commands.LastMessage + ")");
                    Finish();
                    return;
                }
                Job job = Commands.LastJob;
                if (job == null || job == before) return;
                if (!cancelled)
                {
                    JobProgress p = job.Snapshot();
                    if (p.State == JobState.Finished)
                    {
                        poll.Dispose();
                        ExitCode = 1;
                        Out("zipcancel: a extração terminou antes de dar para cancelar (use um ZIP maior)");
                        next();
                        return;
                    }
                    if (p.FilesDone < 2) return;
                    doneAtCancel = p.FilesDone;
                    job.Cancel();
                    cancelled = true;
                    return;
                }
                // a pergunta é modal: o relógio da janela continua batendo dentro dela
                foreach (Form x in Application.OpenForms)
                {
                    if (x == _form || !x.Visible) continue;
                    poll.Dispose();
                    Form dlg = x;
                    string seen = dlg.Text;
                    Action answer = delegate
                    {
                        dlg.DialogResult = remove ? DialogResult.OK : DialogResult.Cancel;
                        After(300, delegate
                        {
                            WaitSettled(System.Diagnostics.Stopwatch.StartNew(), delegate
                            {
                                Out("zipcancel: \"" + seen + "\" " + parts[0] + "; arquivos feitos ao cancelar: " + doneAtCancel + "; trabalho " + job.Snapshot().State +
                                    "; itens no painel: " + _form.LeftPane.List.Items.Count + "; estado: " + _form.StatusText);
                                next();
                            });
                        });
                    };
                    After(PaintDelayMs, delegate
                    {
                        if (png == null) { answer(); return; }
                        SaveShot(dlg, png, delegate(string e) { Out("zipcancel: foto " + (e ?? png)); answer(); });
                    });
                    return;
                }
            };
            poll.Start();
        }

        static void Favorites(string name, string arg, Action next)
        {
            string png = null;
            int n = 0;
            if (name == "favmenu") png = Path.GetFullPath(arg);
            else
            {
                string[] parts = arg.Split(new[] { ':' }, 2);
                if (!int.TryParse(parts[0], out n) || n < 1) { ExitCode = 1; Out(name + ": espera <n> a partir de 1: " + arg); next(); return; }
                if (parts.Length > 1) png = Path.GetFullPath(parts[1]);
            }
            Commands.LastMessage = null;
            typeof(Control).GetMethod("OnClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                .Invoke(_form.FavoritesButton, new object[] { EventArgs.Empty });
            After(PaintDelayMs, delegate
            {
                ToolStripDropDown menu = null;
                foreach (Control c in OwnDropDowns()) { menu = (ToolStripDropDown)c; break; }
                if (menu == null) { ExitCode = 1; Out(name + ": o menu não abriu"); next(); return; }
                var names = new List<string>();
                var items = new List<ToolStripItem>();
                foreach (ToolStripItem it in menu.Items)
                    if (!(it is ToolStripSeparator)) { names.Add(it.Text + (it.Enabled ? "" : " (desligado)")); items.Add(it); }
                string seen = string.Join(", ", names);
                if (name == "favmenu")
                {
                    Out("favmenu: " + seen + "; " + CaptureNative(menu.Handle, png));
                    menu.Close();
                    After(200, next);
                    return;
                }
                if (n > Commands.Favorites.Count) { ExitCode = 1; Out(name + ": não há o favorito " + n + " (" + seen + ")"); menu.Close(); next(); return; }
                ToolStripItem chosen = items[n - 1];
                if (name == "favabrir")
                {
                    string target = Commands.Favorites[n - 1];
                    Pane active = _form.Active;
                    chosen.PerformClick();
                    menu.Close();
                    WaitPane(active, delegate
                    {
                        Out("favabrir: " + chosen.Text + " (" + target + "); painel em " + active.CurrentPath + "; mensagem: " + _form.StatusText);
                        next();
                    });
                    return;
                }
                // botão direito: o mesmo caminho por onde o menu entrega o soltar do botão ao item (o clique que o
                // Windows Forms manda junto, se mandar, também passa por aqui e não pode navegar)
                string pathBefore = _form.Active.CurrentPath;
                var right = new MouseEventArgs(MouseButtons.Right, 1, 10, 10, 0);
                foreach (string step in new[] { "HandleMouseDown", "HandleMouseUp" })
                    typeof(ToolStripItem).GetMethod(step, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                        .Invoke(chosen, new object[] { right });
                After(PaintDelayMs, delegate
                {
                    ToolStripDropDown actions = null;
                    foreach (Control c in OwnDropDowns()) { actions = (ToolStripDropDown)c; break; }
                    if (actions == null) { ExitCode = 1; Out("favremover: o menu do botão direito não abriu"); next(); return; }
                    string shot = png == null ? "sem foto" : CaptureNative(actions.Handle, png);
                    string text = actions.Items.Count > 0 ? actions.Items[0].Text : "(vazio)";
                    actions.Items[0].PerformClick();
                    actions.Close();
                    After(300, delegate
                    {
                        Out("favremover: \"" + text + "\" sobre " + chosen.Text + "; " + shot + "; painel " +
                            (_form.Active.CurrentPath == pathBefore ? "continua em " : "FOI PARA ") + _form.Active.CurrentPath +
                            "; mensagem: " + (Commands.LastMessage ?? "nenhuma") + "; agora " + Commands.Favorites.Count + " favoritos");
                        next();
                    });
                });
            });
        }

        // Espera o painel terminar de listar (até 15 s).
        static void WaitPane(Pane p, Action then)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            After(300, delegate { WhenReadyLong(delegate { return !p.IsLoading || clock.ElapsedMilliseconds > 15000; }, then); });
        }

        static void WhenReadyLong(Func<bool> ready, Action then)
        {
            var poll = new Timer { Interval = PollMs };
            poll.Tick += delegate
            {
                if (!ready()) return;
                poll.Dispose();
                then();
            };
            poll.Start();
        }

        // ------------------------------------------------------------ detalhes do trabalho e opções de cópia

        // resolve:<replace|skip|keepboth|newer> e retry: abre a janela de detalhes do último trabalho, espera a resposta da
        // Lixeira, seleciona todos os conflitos (ou vai à aba Erros) e aperta o botão pelo mesmo caminho do clique. A janela
        // fecha (e recoloca o trabalho na fila); depois, espera tudo terminar e escreve o resultado numa linha.
        static void Decide(string choice, Action next)
        {
            DetailsActions button;
            switch (choice)
            {
                case null: button = DetailsActions.Retry; break;
                case "replace": button = DetailsActions.Replace; break;
                case "skip": button = DetailsActions.Skip; break;
                case "keepboth": button = DetailsActions.KeepBoth; break;
                case "newer": button = DetailsActions.ReplaceIfNewer; break;
                default: ExitCode = 1; Out("resolve: use replace, skip, keepboth ou newer: " + choice); next(); return;
            }
            string label = choice == null ? "retry" : "resolve:" + choice;
            Job job = Commands.LastJob;
            if (job == null) { ExitCode = 1; Out(label + ": nenhum trabalho"); next(); return; }
            string pressed = "a janela não abriu";
            Dialogs.Shown = delegate(Form f)
            {
                Dialogs.Shown = null;
                var d = f as JobDetailsForm;
                if (d == null) { f.Close(); return; }
                WhenReady(delegate { return d.BinAnswered; }, delegate
                {
                    if (button == DetailsActions.Retry) d.ShowTab(DetailsTab.Errors);
                    else
                    {
                        d.ShowTab(DetailsTab.Conflicts);
                        d.SelectAllConflicts();
                    }
                    bool ok = d.Press(button);
                    if (!ok) ExitCode = 1;
                    pressed = ok ? "apertado" : "botão DESLIGADO (" + d.Describe().Replace('\n', ' ') + ")";
                    if (!d.IsDisposed && d.Visible) d.Close();
                });
            };
            Dialogs.JobDetails(_form, job, CopyQueue.Instance);   // modal: volta quando a janela fecha
            Dialogs.Shown = null;
            WaitSettled(System.Diagnostics.Stopwatch.StartNew(), delegate
            {
                JobProgress p = job.Snapshot();
                Out(label + ": " + pressed + "; " + p.State + " copiados=" + p.Copied + " iguais=" + p.Identical + " conflitos=" + p.Conflicts + " erros=" + p.Errors);
                next();
            });
        }

        // detailshot:<png>[:conflitos|:erros|:resumo]: a janela de detalhes do último trabalho, na aba pedida (ou na que
        // abre sozinha; :conflitos também seleciona todas as linhas), foto e fecha sem decidir nada.
        static void DetailShot(string arg, Action next)
        {
            DetailsTab? tab = null;
            foreach (var t in new[] { new KeyValuePair<string, DetailsTab>(":conflitos", DetailsTab.Conflicts),
                new KeyValuePair<string, DetailsTab>(":erros", DetailsTab.Errors), new KeyValuePair<string, DetailsTab>(":resumo", DetailsTab.Summary) })
                if (arg.EndsWith(t.Key, StringComparison.Ordinal)) { tab = t.Value; arg = arg.Substring(0, arg.Length - t.Key.Length); }
            string png = Path.GetFullPath(arg);
            Job job = Commands.LastJob;
            if (job == null) { ExitCode = 1; Out("detailshot: nenhum trabalho"); next(); return; }
            Dialogs.Shown = delegate(Form f)
            {
                Dialogs.Shown = null;
                var d = (JobDetailsForm)f;
                WhenReady(delegate { return d.BinAnswered; }, delegate
                {
                    if (tab.HasValue) d.ShowTab(tab.Value);
                    if (tab == DetailsTab.Conflicts) d.SelectAllConflicts();   // pedida pelo nome: com as linhas selecionadas
                    After(PaintDelayMs, delegate
                    {
                        Out("detailshot: " + SaveNow(d, png) + "; " + d.Describe());
                        d.Close();
                    });
                });
            };
            Dialogs.JobDetails(_form, job, CopyQueue.Instance);
            Dialogs.Shown = null;
            next();
        }

        // optionsshot:<png>[:substituir][:semlixeira]: Shift+F5 na seleção esquerda; com :substituir escolhe Substituir, com
        // :semlixeira troca o destino por uma unidade que não existe (sem Lixeira). Foto e Cancelar: nada começa.
        static void OptionsShot(string arg, Action next)
        {
            bool noBin = false, replace = false;
            for (;;)
            {
                if (arg.EndsWith(":semlixeira", StringComparison.Ordinal)) { noBin = true; arg = arg.Substring(0, arg.Length - 11); }
                else if (arg.EndsWith(":substituir", StringComparison.Ordinal)) { replace = true; arg = arg.Substring(0, arg.Length - 11); }
                else break;
            }
            string png = Path.GetFullPath(arg);
            Job before = Commands.LastJob;
            bool done = false;
            Dialogs.Shown = delegate(Form f)
            {
                Dialogs.Shown = null;
                var o = f as CopyOptionsForm;
                if (o == null) { f.Close(); done = true; return; }
                if (noBin) o.SetDest(UnusedDrive() + @"\Backup");
                if (replace) o.Choose(ConflictPolicy.Replace);
                // com o destino trocado, a consulta só sai depois da pausa da digitação
                After(noBin ? Tuning.OptionsRecheckMs + 100 : 1, delegate
                {
                    WhenReady(delegate { return o.BinAnswered; }, delegate
                    {
                        After(PaintDelayMs, delegate
                        {
                            Out("optionsshot: " + SaveNow(o, png) + "; " + o.Describe());
                            o.DialogResult = DialogResult.Cancel;
                            done = true;
                        });
                    });
                });
            };
            Commands.CopyToOther(_form, true);
            var poll = new Timer { Interval = PollMs };
            var clock = System.Diagnostics.Stopwatch.StartNew();
            poll.Tick += delegate
            {
                if (!done && clock.ElapsedMilliseconds < 15000) return;
                poll.Dispose();
                Dialogs.Shown = null;
                if (!done) { ExitCode = 1; Out("optionsshot: o diálogo não apareceu (" + Commands.LastMessage + ")"); }
                Out("optionsshot: cancelado; " + (Commands.LastJob == before ? "nenhum trabalho começou" : "UM TRABALHO COMEÇOU"));
                next();
            };
            poll.Start();
        }

        // opcoes:<png>[:instalado][:alternar]. O registro é uma chave de teste criada e apagada aqui; o de verdade não é
        // lido nem gravado.
        static void ProgramOptions(string arg, Action next)
        {
            bool installed = false, toggle = false;
            for (;;)
            {
                if (arg.EndsWith(":instalado", StringComparison.Ordinal)) { installed = true; arg = arg.Substring(0, arg.Length - 10); }
                else if (arg.EndsWith(":alternar", StringComparison.Ordinal)) { toggle = true; arg = arg.Substring(0, arg.Length - 9); }
                else break;
            }
            string png = Path.GetFullPath(arg);
            string root = @"Software\PathGrid-Tests\" + Guid.NewGuid().ToString("N");
            string dir = Path.Combine(Settings.Dir, "opcoes-" + Guid.NewGuid().ToString("N"));
            var place = new DefaultPlace { ClassesKey = root + @"\Classes", BackupFile = Path.Combine(dir, "padrao-anterior.json"), RescueFile = Path.Combine(dir, "restaurar-padrao.reg") };
            string exe = Application.ExecutablePath;
            var install = new InstallPlace { Dir = installed ? Path.GetDirectoryName(exe) : Path.Combine(dir, "nao-instalado"), StartMenuDir = dir, UninstallKey = root + @"\Uninstall" };
            Dialogs.Shown = delegate(Form f)
            {
                Dialogs.Shown = null;
                var o = f as OptionsForm;
                if (o == null) { f.Close(); return; }
                WhenReadyLong(delegate { return o.Ready; }, delegate
                {
                    string first = o.Describe();
                    bool clicked = toggle && o.Toggle();
                    WhenReadyLong(delegate { return o.Ready; }, delegate
                    {
                        After(PaintDelayMs, delegate
                        {
                            Out("opcoes: " + SaveNow(o, png) + "; ao abrir: " + first + (toggle ? "; clique: " + (clicked ? "aceito" : "RECUSADO") + "; depois: " + o.Describe() : "")
                                + "; chave de teste ligada: " + (DefaultManager.IsOn(place) ? "sim" : "não"));
                            o.DialogResult = DialogResult.Cancel;
                        });
                    });
                });
            };
            Dialogs.Options(_form, place, install, exe);   // modal: volta quando a janela fecha
            Dialogs.Shown = null;
            try
            {
                if (DefaultManager.IsOn(place)) DefaultManager.TurnOff(place);
                Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(root, false);
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
                Out("opcoes: chave e pasta de teste apagadas");
            }
            catch (Exception ex) { ExitCode = 1; Out("opcoes: a limpeza falhou: " + ex.Message); }
            next();
        }

        // admin:<png>:<recusar|rodar>: a aba Erros do último trabalho, o botão Repetir como administrador, a resposta e a foto.
        static void AdminRetry(string arg, Action next)
        {
            int cut = arg.LastIndexOf(':');
            string mode = cut > 1 ? arg.Substring(cut + 1) : "";
            if (mode != "recusar" && mode != "rodar") { ExitCode = 1; Out("admin: use admin:<png>:recusar ou admin:<png>:rodar"); next(); return; }
            string png = Path.GetFullPath(arg.Substring(0, cut));
            Job job = Commands.LastJob;
            if (job == null) { ExitCode = 1; Out("admin: nenhum trabalho"); next(); return; }
            string dest = _form.RightPane.CurrentPath;
            ElevatedRetry.Launcher was = Commands.ElevatedLauncher;
            if (mode == "recusar") Commands.ElevatedLauncher = delegate { throw new System.ComponentModel.Win32Exception(1223); };
            else Commands.ElevatedLauncher = delegate(string exe, string file, string sha)
            {
                // no lugar da elevação: as negações de acesso da pasta de teste saem, e o pedido roda noutro processo
                var info = new DirectoryInfo(dest);
                System.Security.AccessControl.DirectorySecurity acl = info.GetAccessControl();
                foreach (System.Security.AccessControl.FileSystemAccessRule r in acl.GetAccessRules(true, false, typeof(System.Security.Principal.SecurityIdentifier)))
                    if (r.AccessControlType == System.Security.AccessControl.AccessControlType.Deny) acl.RemoveAccessRuleSpecific(r);
                info.SetAccessControl(acl);
                var psi = new System.Diagnostics.ProcessStartInfo(exe, ElevatedRetry.Arg + " \"" + file + "\" " + sha) { UseShellExecute = false };
                using (System.Diagnostics.Process p = System.Diagnostics.Process.Start(psi)) p.WaitForExit();
            };
            bool done = false;
            Dialogs.Shown = delegate(Form f)
            {
                Dialogs.Shown = null;
                var d = f as JobDetailsForm;
                if (d == null) { f.Close(); done = true; return; }
                WhenReady(delegate { return d.BinAnswered; }, delegate
                {
                    d.ShowTab(DetailsTab.Errors);
                    string before = d.Describe().Replace('\n', ' ');
                    if (!d.PressAdmin())
                    {
                        ExitCode = 1;
                        Out("admin: botão DESLIGADO (" + before + ")");
                        d.Close();
                        done = true;
                        return;
                    }
                    string during = d.Describe().Replace('\n', ' ');
                    WhenReadyLong(delegate { return d.AdminSaid != null; }, delegate
                    {
                        After(PaintDelayMs, delegate
                        {
                            Out("admin: antes: " + before);
                            Out("admin: durante: " + during);
                            Out("admin: resposta: " + d.AdminSaid);
                            Out("admin: " + SaveNow(d, png) + "; depois: " + d.Describe().Replace('\n', ' '));
                            d.Close();
                            done = true;
                        });
                    });
                });
            };
            Dialogs.JobDetails(_form, job, CopyQueue.Instance);
            Dialogs.Shown = null;
            Commands.ElevatedLauncher = was;
            if (!done) { ExitCode = 1; Out("admin: a janela fechou antes da resposta"); }
            JobProgress p2 = job.Snapshot();
            Out("admin: " + p2.State + "; erros pendentes=" + job.PendingErrors.Count + "; diário=" + job.Journal.Count + "; barra de estado: " + _form.StatusText);
            next();
        }

        static string UnusedDrive()
        {
            var used = new HashSet<char>();
            foreach (string d in Environment.GetLogicalDrives()) used.Add(char.ToUpperInvariant(d[0]));
            for (char c = 'Z'; c > 'D'; c--)
                if (!used.Contains(c)) return c + ":";
            return "Q:";
        }

        // Espera a condição (até 10 s) com o relógio desta thread, que segue batendo dentro de uma janela modal.
        static void WhenReady(Func<bool> ready, Action then)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var poll = new Timer { Interval = PollMs };
            poll.Tick += delegate
            {
                if (!ready() && clock.ElapsedMilliseconds < 10000) return;
                poll.Dispose();
                if (!ready()) Out("aviso: a Lixeira do destino não respondeu em 10 s");
                then();
            };
            poll.Start();
        }

        // fila:<linha>:<botão> aperta o botão da linha do painel da fila pelo mesmo caminho do clique (pausar, retomar,
        // continuar, cancelar, subir, descer, iniciar, detalhes, dispensar); fila:limpar aperta "Limpar concluídos".
        static void QueueButton(string arg)
        {
            QueuePanel q = _form.Queue;
            q.RefreshNow();
            bool ok;
            if (arg == "limpar") ok = q.PressRow(-1, RowButtons.None);
            else
            {
                int colon = arg.IndexOf(':'), row;
                RowButtons b;
                if (colon < 0 || !int.TryParse(arg.Substring(0, colon), out row) || !ButtonNamed(arg.Substring(colon + 1), out b))
                {
                    Fail("fila:<linha>:<botão> ou fila:limpar: " + arg);
                    return;
                }
                ok = q.PressRow(row, b);
            }
            if (!ok) ExitCode = 1;
            Out("fila: " + arg + (ok ? " apertado" : " NÃO está na tela"));
        }

        static bool ButtonNamed(string name, out RowButtons b)
        {
            switch (name)
            {
                case "pausar": b = RowButtons.Pause; return true;
                case "retomar": b = RowButtons.Resume; return true;
                case "continuar": b = RowButtons.Continue; return true;
                case "cancelar": b = RowButtons.Cancel; return true;
                case "subir": b = RowButtons.Up; return true;
                case "descer": b = RowButtons.Down; return true;
                case "iniciar": b = RowButtons.StartNow; return true;
                case "detalhes": b = RowButtons.Details; return true;
                case "dispensar": b = RowButtons.Dismiss; return true;
            }
            b = RowButtons.None;
            return false;
        }

        // fechar:<png>[:continuar]: pede para fechar a janela. Com a pergunta aberta (o relógio desta thread continua batendo
        // dentro dela), tira a foto e responde "Cancelar cópias e sair" ou, com :continuar, "Continuar copiando" (e segue).
        static void CloseWindow(string arg, Action next)
        {
            const string keepSuffix = ":continuar", copySuffix = ":copiar";
            bool keep = arg.EndsWith(keepSuffix, StringComparison.Ordinal);
            bool copyAfter = arg.EndsWith(copySuffix, StringComparison.Ordinal);
            if (copyAfter) arg = arg.Substring(0, arg.Length - copySuffix.Length);
            string png = Path.GetFullPath(keep ? arg.Substring(0, arg.Length - keepSuffix.Length) : arg);
            bool active = CopyQueue.Instance.HasActive;
            string seen = null;
            After(1200, delegate
            {
                Form dlg = OpenDialog();
                if (dlg == null) return;
                seen = dlg.Text;
                Out("fechar: pergunta \"" + seen + "\"; " + SaveNow(dlg, png) + "; resposta: " + (keep ? "Continuar copiando" : "Cancelar cópias e sair"));
                dlg.DialogResult = keep ? DialogResult.Cancel : DialogResult.OK;
            });
            _form.Close();   // com a pergunta aberta, só volta quando ela fecha
            if (_form.IsDisposed) { Out("fechar: fechou sem perguntar (ativo=" + active + ")"); return; }
            if (seen == null) { Out("fechar: nenhuma pergunta e a janela continua aberta (ativo=" + active + ")"); ExitCode = 1; next(); return; }
            if (keep) { After(300, delegate { Out("fechar: a janela continua aberta; ativo=" + CopyQueue.Instance.HasActive); next(); }); return; }
            Out("fechar: cancelando; a janela fecha sozinha quando a fila parar");
            if (copyAfter) CopyWhileClosing();
        }

        // segundoplano:<png>[:abrir]
        static void Background(string arg, Action next)
        {
            const string openSuffix = ":abrir";
            bool open = arg.EndsWith(openSuffix, StringComparison.Ordinal);
            string png = Path.GetFullPath(open ? arg.Substring(0, arg.Length - openSuffix.Length) : arg);
            string seen = null;
            After(1200, delegate
            {
                Form dlg = OpenDialog();
                if (dlg == null) return;
                seen = dlg.Text;
                var labels = new List<string>();
                foreach (Control c in dlg.Controls) if (c is PButton) labels.Add(c.Text);
                Out("segundoplano: pergunta \"" + seen + "\" com os botões [" + string.Join(" | ", labels) + "]; " + SaveNow(dlg, png));
                dlg.DialogResult = DialogResult.Retry;
            });
            _form.Close();   // com a pergunta aberta, só volta quando ela fecha
            if (seen == null || !_form.InBackground)
            {
                ExitCode = 1;
                Out("segundoplano: a janela NÃO foi para o segundo plano (pergunta=" + (seen ?? "nenhuma") + ")");
                next();
                return;
            }
            Out("segundoplano: janela visível=" + _form.Visible + "; ícone: " + _form.TrayTip + "; balão: " + _form.TrayBalloon + "; fila ativa=" + CopyQueue.Instance.HasActive);
            string lastTip = _form.TrayTip, lastBalloon = _form.TrayBalloon;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var poll = new Timer { Interval = PollMs };
            poll.Tick += delegate
            {
                if (_form.IsDisposed) { poll.Dispose(); return; }
                if (_form.TrayTip != null && _form.TrayTip != lastTip) { lastTip = _form.TrayTip; Out("segundoplano: " + clock.ElapsedMilliseconds + " ms: ícone: " + lastTip); }
                if (_form.TrayBalloon != lastBalloon) { lastBalloon = _form.TrayBalloon; Out("segundoplano: " + clock.ElapsedMilliseconds + " ms: balão: " + lastBalloon); }
                if (open && clock.ElapsedMilliseconds >= 1500)
                {
                    poll.Dispose();
                    _form.OpenFromOutside("");   // o que a segunda abertura do programa manda pelo canal
                    Out("segundoplano: aberta de fora: janela visível=" + _form.Visible + "; em segundo plano=" + _form.InBackground + "; fila ativa=" + CopyQueue.Instance.HasActive);
                    next();
                }
            };
            poll.Start();
            _form.FormClosed += delegate
            {
                Out("segundoplano: a janela fechou sozinha " + clock.ElapsedMilliseconds + " ms depois de sumir; fila ativa=" + CopyQueue.Instance.HasActive + "; último balão: " + lastBalloon);
            };
        }

        // fechar:<png>:copiar — com a janela esperando para fechar, um comando de copiar tem de ser recusado, e um
        // trabalho posto direto na fila (como o desfazer faz) tem de ser cancelado antes de a janela fechar.
        static void CopyWhileClosing()
        {
            Job before = Commands.LastJob;
            Commands.CopyToOther(_form, false);
            Out("fechar: copiar durante o fechamento: " + (Commands.LastJob != before ? "COMEÇOU (errado)" : Commands.LastMessage));
            var paths = new List<string>();
            foreach (Item it in _form.LeftPane.Selection) paths.Add(it.Path);
            Job direct = CopyQueue.Instance.Enqueue(new JobSpec
            {
                Kind = JobKind.Copy, Source = _form.LeftPane.Provider, Dest = _form.RightPane.Provider,
                SourcePaths = paths, DestDir = _form.RightPane.CurrentPath
            });
            Out("fechar: um trabalho entrou direto na fila durante o fechamento");
            _form.FormClosed += delegate
            {
                JobProgress p = direct.Snapshot();
                Out("fechar: ao fechar, o trabalho direto está " + p.State + " (copiados=" + p.Copied + "); fila ativa=" + CopyQueue.Instance.HasActive);
            };
        }

        // copiapresa:<ms> — copia a seleção esquerda para o painel direito por um destino cuja primeira gravação fica presa
        // <ms> ignorando o cancelamento, como um dispositivo que não responde. Segue sem esperar a cópia.
        static string _stuckTemp;   // temporário aleatório do primeiro item da cópia presa

        static void StuckCopy(string arg, Action next)
        {
            int ms;
            if (!int.TryParse(arg, out ms) || ms < 1) { Fail("copiapresa:<ms> espera um número: " + arg); Finish(); return; }
            var paths = new List<string>();
            foreach (Item it in _form.LeftPane.Selection) paths.Add(it.Path);
            if (paths.Count == 0) { Fail("copiapresa: nada selecionado à esquerda"); Finish(); return; }
            _stuckTemp = null;
            Job job = Commands.Start(_form, new JobSpec
            {
                Kind = JobKind.Copy, Source = _form.LeftPane.Provider, Dest = new StuckLocation(_form.RightPane.Provider, ms),
                SourcePaths = paths, DestDir = _form.RightPane.CurrentPath
            });
            Out("copiapresa: " + (job != null ? "começou; a primeira gravação fica presa " + ms + " ms" : Commands.LastMessage));
            After(1500, next);
        }

        // fecharpresa:<png>:<esperar|sair> — pede para fechar com a cópia presa: responde "Cancelar cópias e sair" (foto
        // <png>-pergunta.png), tira a foto da janela esperando (<png>-esperando.png) e espera a pergunta do prazo; tira a
        // foto dela (<png>.png) e responde "Continuar esperando" ou "Sair assim mesmo". Quando a janela fecha, diz depois
        // de quanto tempo e se o temporário da cópia presa ficou no disco.
        static void CloseStuck(string arg)
        {
            int colon = arg.LastIndexOf(':');
            string answer = colon < 0 ? "" : arg.Substring(colon + 1);
            if (answer != "esperar" && answer != "sair") { Fail("fecharpresa:<png>:<esperar|sair>: " + arg); Finish(); return; }
            string png = Path.GetFullPath(arg.Substring(0, colon));
            string baseName = png.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? png.Substring(0, png.Length - 4) : png;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            _form.FormClosed += delegate
            {
                string temp = _stuckTemp;
                Out("fecharpresa: a janela fechou depois de " + clock.ElapsedMilliseconds + " ms; fila ativa=" + CopyQueue.Instance.HasActive
                    + (temp == null ? "" : "; temporário " + temp + (File.Exists(temp) ? " FICOU no disco" : " não está no disco")));
            };
            After(1200, delegate
            {
                Form dlg = OpenDialog();
                if (dlg == null) return;
                Out("fecharpresa: primeira pergunta; " + SaveNow(dlg, baseName + "-pergunta.png"));
                dlg.DialogResult = DialogResult.OK;
            });
            _form.Close();   // com a pergunta aberta, só volta quando ela fecha
            if (_form.IsDisposed) { Out("fecharpresa: fechou sem perguntar"); return; }
            Out("fecharpresa: cancelando; esperando a pergunta do prazo");
            After(3000, delegate
            {
                if (_form.IsDisposed) return;
                Out("fecharpresa: linha de estado: " + _form.StatusText + "; " + SaveNow(_form, baseName + "-esperando.png"));
            });
            var poll = new Timer { Interval = 200 };
            bool answered = false;
            poll.Tick += delegate
            {
                if (_form.IsDisposed || answered) { poll.Dispose(); return; }
                Form dlg = OpenDialog();
                if (dlg == null) return;
                answered = true;
                poll.Dispose();
                Out("fecharpresa: pergunta do prazo depois de " + clock.ElapsedMilliseconds + " ms; " + SaveNow(dlg, png)
                    + "; resposta: " + (answer == "sair" ? CloseRules.TextLeaveAnyway : CloseRules.TextKeepWaiting));
                dlg.DialogResult = answer == "sair" ? DialogResult.OK : DialogResult.Cancel;
            };
            poll.Start();
        }

        // sessao:<espera|cancela|forcada> — o pedido do Windows para encerrar a sessão, entregue à janela dentro do processo
        // (WM_QUERYENDSESSION). Diz o que a janela respondeu, o motivo registrado e se apareceu alguma pergunta (ninguém
        // está lá para responder: uma pergunta é fechada aqui e conta como erro). Depois: espera, a janela fecha sozinha
        // quando o trabalho parar; cancela, o Windows desiste (WM_ENDSESSION 0) e a janela tem de continuar aberta;
        // forcada, o Windows encerra assim mesmo (WM_ENDSESSION 1) e o registro tem de dizer o que ficou para trás.
        const int WM_QUERYENDSESSION = 0x0011, WM_ENDSESSION = 0x0016;
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool ShutdownBlockReasonQuery(IntPtr h, System.Text.StringBuilder buf, ref int size);

        static void SessionEnd(string arg, Action next)
        {
            if (arg != "espera" && arg != "cancela" && arg != "forcada") { Fail("sessao:<espera|cancela|forcada>: " + arg); Finish(); return; }
            var clock = System.Diagnostics.Stopwatch.StartNew();
            string asked = null;
            After(1500, delegate
            {
                Form dlg = OpenDialog();
                if (dlg == null) return;
                asked = dlg.Text;
                dlg.DialogResult = DialogResult.Cancel;
            });
            IntPtr answer = SendMessageW(_form.Handle, WM_QUERYENDSESSION, UIntPtr.Zero, IntPtr.Zero);
            Out("sessao: WM_QUERYENDSESSION respondido em " + clock.ElapsedMilliseconds + " ms com " + answer + (answer == IntPtr.Zero ? " (segura)" : " (pode encerrar)")
                + "; motivo: " + BlockReason() + "; ativo=" + CopyQueue.Instance.HasActive);
            _form.FormClosed += delegate
            {
                Out("sessao: a janela fechou depois de " + clock.ElapsedMilliseconds + " ms; fila ativa=" + CopyQueue.Instance.HasActive
                    + "; motivo: " + BlockReason());
            };
            After(2000, delegate
            {
                if (asked != null) { ExitCode = 1; Out("sessao: ERRO, apareceu a pergunta \"" + asked + "\" durante o encerramento"); }
                if (_form.IsDisposed) return;
                Out("sessao: linha de estado: " + _form.StatusText);
                if (arg == "espera") return;   // a janela fecha sozinha quando o trabalho parar
                SendMessageW(_form.Handle, WM_ENDSESSION, arg == "forcada" ? new UIntPtr(1) : UIntPtr.Zero, IntPtr.Zero);
                if (arg == "forcada")
                {
                    string log = "";
                    try
                    {
                        string[] lines = File.ReadAllLines(Log.FilePath);
                        for (int i = Math.Max(0, lines.Length - 3); i < lines.Length; i++) log += "\n  " + lines[i];
                    }
                    catch (Exception ex) { log = ex.Message; }
                    Out("sessao: WM_ENDSESSION 1; fim do registro:" + log);
                    return;   // o processo seguiria até o Windows o encerrar; aqui a janela fecha quando o trabalho parar
                }
                After(500, delegate
                {
                    Out("sessao: WM_ENDSESSION 0; janela aberta=" + !_form.IsDisposed + "; fechando=" + _form.ClosingForCopies
                        + "; motivo: " + BlockReason() + "; linha de estado: " + _form.StatusText);
                    next();
                });
            });
        }

        static string BlockReason()
        {
            if (_form.IsDisposed) return "(janela fechada)";
            var buf = new System.Text.StringBuilder(256);
            int size = buf.Capacity;
            return ShutdownBlockReasonQuery(_form.Handle, buf, ref size) ? "\"" + buf.ToString() + "\"" : "nenhum";
        }

        // Destino de teste: a primeira gravação fica presa o tempo pedido, sem ver o cancelamento; o resto passa direto.
        sealed class StuckLocation : ILocation
        {
            readonly ILocation _d;
            readonly int _holdMs;
            int _held;

            public StuckLocation(ILocation inner, int holdMs) { _d = inner; _holdMs = holdMs; }

            public IWriter OpenWrite(string finalPath, long sizeHint) { return new StuckWriter(this, _d.OpenWrite(finalPath, sizeHint)); }

            sealed class StuckWriter : IWriter
            {
                readonly StuckLocation _o;
                readonly IWriter _w;
                public StuckWriter(StuckLocation o, IWriter w) { _o = o; _w = w; _stuckTemp = w.TempPath; }
                public string TempPath { get { return _w.TempPath; } }
                public void Write(Block b)
                {
                    if (System.Threading.Interlocked.Exchange(ref _o._held, 1) == 0) System.Threading.Thread.Sleep(_o._holdMs);
                    _w.Write(b);
                }
                public void Close(bool flush) { _w.Close(flush); }
                public void Commit(Item source, bool replaceExisting) { _w.Commit(source, replaceExisting); }
                public void Abort() { _w.Abort(); }
                public void Dispose() { _w.Dispose(); }
            }

            public void List(string dir, Action<IList<Item>> onChunk, System.Threading.CancellationToken ct) { _d.List(dir, onChunk, ct); }
            public Item Stat(string path) { return _d.Stat(path); }
            public IReader OpenRead(string path, long sizeHint, bool noCache, bool readAhead = false) { return _d.OpenRead(path, sizeHint, noCache, readAhead); }
            public void CreateDir(string path) { _d.CreateDir(path); }
            public void Rename(string path, string newPath) { _d.Rename(path, newPath); }
            public void DeletePermanent(string path) { _d.DeletePermanent(path); }
            public void DeletePermanent(string path, Action checkpoint, Action<string> deleted) { _d.DeletePermanent(path, checkpoint, deleted); }
            public void RemoveEmptyDir(string path) { _d.RemoveEmptyDir(path); }
            public string FileId(string path) { return _d.FileId(path); }
            public string RealPath(string path) { return _d.RealPath(path); }
            public bool CanRecycle(string path) { return _d.CanRecycle(path); }
            public IList<string> Recycle(IList<string> paths) { return _d.Recycle(paths); }
            public void Restore(string token, string originalPath) { _d.Restore(token, originalPath); }
            public long FreeSpace(string path) { return _d.FreeSpace(path); }
            public bool SameVolume(string a, string b) { return _d.SameVolume(a, b); }
            public string VolumeOf(string path) { return _d.VolumeOf(path); }
            public string DeviceKey(string path) { return _d.DeviceKey(path); }
            public DeviceKind KindOf(string path) { return _d.KindOf(path); }
            public bool IsOnline(string path) { return _d.IsOnline(path); }
        }

        static Form OpenDialog()
        {
            foreach (Form x in Application.OpenForms)
                if (x != _form && x.Visible) return x;
            return null;
        }

        // Foto gravada aqui mesmo: a janela pode fechar e o processo sair logo depois.
        static string SaveNow(Form w, string file)
        {
            try
            {
                using (var bmp = new Bitmap(w.Width, w.Height))
                {
                    w.DrawToBitmap(bmp, new Rectangle(Point.Empty, w.Size));
                    bmp.Save(file, ImageFormat.Png);
                }
                return "foto em " + file;
            }
            catch (Exception ex) { return "foto falhou: " + ex.Message; }
        }

        // menu:<png>[:teclado]: o pedido de menu chega à lista esquerda como chega do Windows (WM_CONTEXTMENU no ponto da
        // primeira linha selecionada, ou na área vazia; com :teclado, sem ponto, como a tecla Menu). Enquanto o menu está
        // aberto, o relógio desta thread continua batendo dentro dele: tira a foto e fecha sem escolher nada.
        static void ShowMenu(string arg, Action next)
        {
            const string kbSuffix = ":teclado";
            bool keyboard = arg.EndsWith(kbSuffix, StringComparison.Ordinal);
            string png = Path.GetFullPath(keyboard ? arg.Substring(0, arg.Length - kbSuffix.Length) : arg);
            FileList list = _form.LeftPane.List;
            IntPtr lp = MenuPoint(keyboard);
            string seen = "nenhum menu apareceu em 15 s";
            int ticks = 0, found = 0;
            var poll = new Timer { Interval = 200 };
            poll.Tick += delegate
            {
                ticks++;
                IntPtr w = MenuWindow();
                if (w != IntPtr.Zero) found++;
                if (found < 8 && ticks < 75) return;   // aberto há pouco: espera a animação, os ícones e o texto
                poll.Dispose();
                if (w != IntPtr.Zero)
                {
                    RECT rr;
                    GetWindowRect(w, out rr);
                    seen = "aberto (" + (rr.Right - rr.Left) + "x" + (rr.Bottom - rr.Top) + "); " + CaptureNative(w, png);
                    EndMenu();   // fecha sem escolher
                }
            };
            poll.Start();
            Commands.LastMessage = null;
            // a mensagem só volta quando o menu fecha
            SendMessageW(list.Handle, 0x7B /*WM_CONTEXTMENU*/, (UIntPtr)(ulong)list.Handle.ToInt64(), lp);
            poll.Dispose();
            Action report = delegate
            {
                WaitSettled(System.Diagnostics.Stopwatch.StartNew(), delegate
                {
                    Out("menu: " + (keyboard ? "teclado; " : "mouse; ") + seen + "; seleção=" + _form.LeftPane.Selection.Count +
                        "; mensagem: " + (Commands.LastMessage ?? "nenhuma"));
                    next();
                });
            };
            if (found > 0) { report(); return; }
            // o menu do Windows não veio: o próprio (ContextMenuStrip) não prende a mensagem; foto dele e fecha
            After(800, delegate
            {
                foreach (Control c in OwnDropDowns())
                {
                    var dd = (ToolStripDropDown)c;
                    var names = new List<string>();
                    foreach (ToolStripItem it in dd.Items)
                        if (!(it is ToolStripSeparator)) names.Add(it.Text + (it.Enabled ? "" : " (desligado)"));
                    seen = "menu próprio: " + string.Join(", ", names) + "; " + CaptureNative(dd.Handle, png);
                    dd.Close();
                    break;
                }
                report();
            });
        }

        // O lParam de WM_CONTEXTMENU: o ponto da primeira linha selecionada da lista esquerda (ou da área vazia), em
        // coordenadas da tela; -1 = pelo teclado.
        static IntPtr MenuPoint(bool keyboard)
        {
            if (keyboard) return new IntPtr(-1);
            FileList list = _form.LeftPane.List;
            IList<Item> sel = _form.LeftPane.Selection;
            Point client;
            Rectangle r = sel.Count > 0 ? list.NameTextBounds(sel[0].Name) : Rectangle.Empty;
            if (!r.IsEmpty) client = new Point(r.X + Theme.S(10), r.Y + r.Height / 2);
            else client = new Point(Theme.S(40), list.ClientSize.Height - Theme.S(8));
            Point s = list.PointToScreen(client);
            return new IntPtr((s.Y << 16) | (s.X & 0xFFFF));
        }

        // menuverb:<verbo>: o mesmo pedido de menu, mas sem mostrar: o comando com esse verbo é escolhido como se fosse
        // clicado (passa pelo encaminhamento aos comandos do programa ou vai ao Windows). Com properties, espera a janela
        // de propriedades do item, tira a foto (bin\t21-menuverb-properties.png) e a fecha.
        static void ChooseFromMenu(string verb, Action next)
        {
            FileList list = _form.LeftPane.List;
            IList<Item> sel = _form.LeftPane.Selection;
            string name = sel.Count > 0 ? (sel[0].Name ?? Path.GetFileName(sel[0].Path)) : null;
            Job before = Commands.LastJob;
            Commands.LastMessage = null;
            PathGrid.Shell.ShellMenu.ChooseVerb = verb;
            try { SendMessageW(list.Handle, 0x7B /*WM_CONTEXTMENU*/, (UIntPtr)(ulong)list.Handle.ToInt64(), MenuPoint(false)); }
            finally { PathGrid.Shell.ShellMenu.ChooseVerb = null; }
            string after = "pasta=" + _form.LeftPane.CurrentPath + "; caixa do nome " + (_form.LeftPane.Renaming ? "aberta" : "fechada") +
                "; trabalho " + (Commands.LastJob == before ? "nenhum" : Commands.LastJob.Spec.Kind.ToString());
            if (verb != "properties" || name == null)
            {
                WaitSettled(System.Diagnostics.Stopwatch.StartNew(), delegate
                {
                    Out("menuverb: " + verb + "; " + after + "; mensagem: " + (Commands.LastMessage ?? "nenhuma"));
                    next();
                });
                return;
            }
            IntPtr main = _form.Handle;
            string png = Path.GetFullPath(Path.Combine("bin", "t21-menuverb-properties.png"));
            Starter.Shared.Run(delegate
            {
                IntPtr w = IntPtr.Zero;
                var clock = System.Diagnostics.Stopwatch.StartNew();
                while (w == IntPtr.Zero && clock.ElapsedMilliseconds < 10000)
                {
                    w = FindOwnWindow(main, name);
                    if (w == IntPtr.Zero) System.Threading.Thread.Sleep(100);
                }
                string line;
                if (w == IntPtr.Zero) line = "nenhuma janela de propriedades apareceu";
                else
                {
                    System.Threading.Thread.Sleep(1500);
                    line = "janela de propriedades aberta; " + CaptureNative(w, png);
                    PostMessageW(w, 0x10 /*WM_CLOSE*/, UIntPtr.Zero, IntPtr.Zero);
                    var closing = System.Diagnostics.Stopwatch.StartNew();
                    while (IsWindow(w) && closing.ElapsedMilliseconds < 5000) System.Threading.Thread.Sleep(100);
                    line += IsWindow(w) ? "; NÃO fechou" : "; fechou";
                }
                try { _form.BeginInvoke((Action)delegate { Out("menuverb: properties; " + line); next(); }); }
                catch (InvalidOperationException) { }
            });
        }

        // Menus do WinForms abertos agora (janelas de topo visíveis deste processo que são ToolStripDropDown).
        static List<Control> OwnDropDowns()
        {
            var list = new List<Control>();
            uint pid = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
            EnumWindows(delegate(IntPtr h, IntPtr l)
            {
                uint wp;
                GetWindowThreadProcessId(h, out wp);
                if (wp != pid || !IsWindowVisible(h)) return true;
                Control c = Control.FromHandle(h);
                if (c is ToolStripDropDown) list.Add(c);
                return true;
            }, IntPtr.Zero);
            return list;
        }

        // A janela de menu (classe #32768) visível deste processo.
        static IntPtr MenuWindow()
        {
            uint pid = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
            IntPtr found = IntPtr.Zero;
            EnumWindows(delegate(IntPtr h, IntPtr l)
            {
                uint wp;
                GetWindowThreadProcessId(h, out wp);
                if (wp != pid || !IsWindowVisible(h)) return true;
                var sb = new System.Text.StringBuilder(64);
                GetClassNameW(h, sb, sb.Capacity);
                if (sb.ToString() != "#32768") return true;
                found = h;
                return false;
            }, IntPtr.Zero);
            return found;
        }

        [DllImport("user32.dll")] static extern bool EndMenu();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassNameW(IntPtr h, System.Text.StringBuilder s, int n);

        static DragEventArgs _drag;   // o último sobre:, para o soltar

        static bool DragOverRight(string arg, out string result)
        {
            // o nome pode ter ":" (unidades em "Este Computador"): a tecla só conta no fim
            string row = arg, key = null;
            foreach (string k in new[] { ":ctrl", ":shift" })
                if (arg.EndsWith(k, StringComparison.Ordinal)) { row = arg.Substring(0, arg.Length - k.Length); key = k.Substring(1); }
            int keys = 1;   // botão esquerdo
            if (key != null) keys |= key == "ctrl" ? 8 : 4;
            FileList list = _form.RightPane.List;
            Point client;
            if (row == "-") client = new Point(Theme.S(40), list.ClientSize.Height - Theme.S(8));
            else
            {
                Rectangle r = list.NameTextBounds(row);
                if (r.IsEmpty) { result = "linha não encontrada no painel direito: " + row; return false; }
                client = new Point(r.X + Theme.S(10), r.Y + r.Height / 2);
            }
            var paths = new List<string>();
            foreach (Item it in _form.LeftPane.Selection) paths.Add(it.Path);
            Point screen = list.PointToScreen(client);
            IDataObject data = PathGrid.Shell.ClipboardFiles.ForDrag(paths);
            var e = new DragEventArgs(data, keys, screen.X, screen.Y, DragDropEffects.Copy | DragDropEffects.Move, DragDropEffects.None);
            RaiseDrag("OnDragEnter", e);
            var e2 = new DragEventArgs(data, keys, screen.X, screen.Y, DragDropEffects.Copy | DragDropEffects.Move, DragDropEffects.None);
            RaiseDrag("OnDragOver", e2);
            _drag = e2;
            result = paths.Count + " itens sobre " + row + (key != null ? " com " + key : "") + ": efeito=" + e2.Effect +
                ", linha destacada=" + (list.DropRow >= 0 ? list.Model[list.DropRow].Name : "nenhuma");
            return true;
        }

        static void RaiseDrag(string method, DragEventArgs e)
        {
            typeof(Control).GetMethod(method, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                .Invoke(_form.RightPane.List, new object[] { e });
        }

        static Control Focused()
        {
            IntPtr h = GetFocus();
            return h == IntPtr.Zero ? null : Control.FromChildHandle(h);
        }

        static string Describe(Control c)
        {
            return c == null ? "(nada em foco)" : c.GetType().Name;
        }

        // Uma tecla com Alt/Ctrl/Shift ("alt+left", "ctrl+r", "esc") no controle em foco, pelo mesmo caminho do laço de
        // mensagens (PreProcessMessage, depois o próprio controle), com os modificadores só no estado desta thread.
        static string PressKey(string spec)
        {
            bool alt = false, ctrl = false, shift = false;
            Keys key = Keys.None;
            foreach (string part in spec.ToLowerInvariant().Split('+'))
            {
                if (part == "alt") alt = true;
                else if (part == "ctrl") ctrl = true;
                else if (part == "shift") shift = true;
                else if (part == "esc") key = Keys.Escape;
                else
                    try { key = (Keys)Enum.Parse(typeof(Keys), part, true); }
                    catch (ArgumentException) { return "(tecla desconhecida)"; }
            }
            Control c = Focused();
            if (c == null || key == Keys.None) return "(nada em foco)";
            var state = new byte[256];
            GetKeyboardState(state);
            var old = (byte[])state.Clone();
            if (alt) state[0x12] = 0x80;
            if (ctrl) state[0x11] = 0x80;
            if (shift) state[0x10] = 0x80;
            SetKeyboardState(state);
            try
            {
                int id = alt ? 0x104 /*WM_SYSKEYDOWN*/ : 0x100 /*WM_KEYDOWN*/;
                IntPtr lp = (IntPtr)(alt ? (1 | (1 << 29)) : 1);
                Message m = Message.Create(c.Handle, id, (IntPtr)(int)key, lp);
                if (c.PreProcessControlMessage(ref m) == PreProcessControlState.MessageProcessed)
                    return "em " + Describe(c) + ", tratada por ProcessCmdKey";
                SendMessageW(c.Handle, (uint)id, (UIntPtr)(uint)key, lp);
                return "em " + Describe(c) + ", entregue ao controle";
            }
            finally { SetKeyboardState(old); }
        }

        [DllImport("user32.dll")] static extern IntPtr GetFocus();
        [DllImport("user32.dll")] static extern bool GetKeyboardState(byte[] s);
        [DllImport("user32.dll")] static extern bool SetKeyboardState(byte[] s);

        static string EditState(Pane p)
        {
            return "pasta=" + p.CurrentPath + " caixa=" + (p.Renaming ? "\"" + p.EditText + "\" em " + p.EditBounds : "fechada") +
                " cabeçalho até " + p.List.HeaderBottom;
        }

        [DllImport("user32.dll")] static extern IntPtr SendMessageW(IntPtr h, uint m, UIntPtr w, IntPtr l);

        static void After(int ms, Action a)
        {
            var t = new Timer { Interval = ms };
            t.Tick += delegate { t.Dispose(); a(); };
            t.Start();
        }

        // Foto de uma janela, gravada fora da thread da interface. done(null) quando gravou, ou o erro; na thread da
        // interface.
        static void SaveShot(Form w, string file, Action<string> done)
        {
            Bitmap bmp;
            try
            {
                w.Update();
                bmp = new Bitmap(w.Width, w.Height);
                w.DrawToBitmap(bmp, new Rectangle(Point.Empty, w.Size));
            }
            catch (Exception ex) { done("não foi possível capturar: " + ex.Message); return; }
            string full = Path.GetFullPath(file);
            _savingShots++;
            Starter.Shared.Run(delegate
            {
                string error = null;
                try { using (bmp) bmp.Save(full, ImageFormat.Png); }
                catch (Exception ex) { error = "a foto não foi salva em " + full + ": " + ex.Message; }
                try { _form.BeginInvoke((Action)delegate { _savingShots--; done(error); }); }
                catch (InvalidOperationException) { }
            });
        }

        static int _savingShots;

        // Alt+Enter no item em foco. Fora da thread da interface: acha a janela, espera a thread que a pediu já ter tido
        // tempo de acabar, confere se ela ainda responde, tira a foto e fecha.
        static void Properties(string file, Action next)
        {
            Item it = _form.LeftPane.List.FocusedItemOrNull;
            string name = it == null ? null : (it.Name ?? Path.GetFileName(it.Path));
            Commands.Properties(_form);
            IntPtr main = _form.Handle;
            string full = Path.GetFullPath(file);
            Starter.Shared.Run(delegate
            {
                string line;
                IntPtr w = IntPtr.Zero;
                var clock = System.Diagnostics.Stopwatch.StartNew();
                while (name != null && w == IntPtr.Zero && clock.ElapsedMilliseconds < 10000)
                {
                    w = FindOwnWindow(main, name);
                    if (w == IntPtr.Zero) System.Threading.Thread.Sleep(100);
                }
                if (w == IntPtr.Zero) line = "nenhuma janela de propriedades apareceu (" + (Commands.LastMessage ?? "sem mensagem") + ")";
                else
                {
                    System.Threading.Thread.Sleep(4000);   // a thread do comando já teria acabado, se não tratasse as mensagens
                    UIntPtr r;
                    bool alive = IsWindow(w) && SendMessageTimeoutW(w, 0 /*WM_NULL*/, UIntPtr.Zero, IntPtr.Zero, 2 /*ABORTIFHUNG*/, 2000, out r) != IntPtr.Zero;
                    string shot = alive ? CaptureNative(w, full) : "sem foto";
                    PostMessageW(w, 0x10 /*WM_CLOSE*/, UIntPtr.Zero, IntPtr.Zero);
                    var closing = System.Diagnostics.Stopwatch.StartNew();
                    while (IsWindow(w) && closing.ElapsedMilliseconds < 5000) System.Threading.Thread.Sleep(100);
                    line = (Commands.LastShellInfo ?? "?") + "; " + (alive ? "respondendo 4 s depois" : "NÃO responde 4 s depois") +
                        "; " + shot + "; " + (IsWindow(w) ? "NÃO fechou" : "fechou");
                }
                try { _form.BeginInvoke((Action)delegate { Out("properties: " + line); next(); }); }
                catch (InvalidOperationException) { }
            });
        }

        static IntPtr FindOwnWindow(IntPtr main, string name)
        {
            uint pid = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
            IntPtr found = IntPtr.Zero;
            EnumWindows(delegate(IntPtr h, IntPtr l)
            {
                uint wp;
                GetWindowThreadProcessId(h, out wp);
                if (wp != pid || h == main || !IsWindowVisible(h)) return true;
                var sb = new System.Text.StringBuilder(512);
                GetWindowTextW(h, sb, sb.Capacity);
                if (sb.ToString().IndexOf(name, StringComparison.OrdinalIgnoreCase) < 0) return true;
                found = h;
                return false;
            }, IntPtr.Zero);
            return found;
        }

        static string CaptureNative(IntPtr w, string file)
        {
            try
            {
                RECT r;
                GetWindowRect(w, out r);
                using (var bmp = new Bitmap(Math.Max(1, r.Right - r.Left), Math.Max(1, r.Bottom - r.Top)))
                {
                    using (Graphics g = Graphics.FromImage(bmp))
                    {
                        IntPtr hdc = g.GetHdc();
                        try { PrintWindow(w, hdc, 2 /*PW_RENDERFULLCONTENT*/); }
                        finally { g.ReleaseHdc(hdc); }
                    }
                    bmp.Save(file, ImageFormat.Png);
                }
                return "foto em " + file;
            }
            catch (Exception ex) { return "foto falhou: " + ex.Message; }
        }

        [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
        delegate bool EnumWindowsProc(IntPtr h, IntPtr l);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc f, IntPtr l);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextW(IntPtr h, System.Text.StringBuilder s, int n);
        [DllImport("user32.dll")] static extern IntPtr SendMessageTimeoutW(IntPtr h, uint m, UIntPtr w, IntPtr l, uint flags, uint ms, out UIntPtr r);
        [DllImport("user32.dll")] static extern bool PostMessageW(IntPtr h, uint m, UIntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);

        // Espera o que o comando disparou: as operações dele, a fila ociosa (fora da thread da interface) e a releitura
        // dos dois painéis.
        static volatile string _startLine;
        static System.Diagnostics.Stopwatch _moveClock;   // F6: do comando até a fila e os painéis assentarem

        // Mede o início do trabalho: quanto o comando levou, quando entrou em Running e quando o primeiro byte foi gravado.
        // Uma thread à parte olha o Snapshot a cada milissegundo, sem tocar na interface.
        static void WatchStart(Job job, System.Diagnostics.Stopwatch start, long called)
        {
            var t = new System.Threading.Thread(delegate ()
            {
                long running = -1, first = -1;
                while (start.ElapsedMilliseconds < 120000)
                {
                    JobProgress p = job.Snapshot();
                    if (running < 0 && p.State != JobState.Queued) running = start.ElapsedMilliseconds;
                    if (p.BytesDone > 0 || p.Copied > 0) { first = start.ElapsedMilliseconds; break; }
                    if (p.State == JobState.Finished || p.State == JobState.Cancelled) break;
                    System.Threading.Thread.Sleep(1);
                }
                _startLine = "início: comando " + called + " ms, Running " + running + " ms, primeiro byte " + first + " ms";
            });
            t.IsBackground = true;
            t.Start();
        }

        static void WaitSettled(System.Diagnostics.Stopwatch clock, Action then)
        {
            var poll = new Timer { Interval = PollMs };
            poll.Tick += delegate
            {
                if (clock.ElapsedMilliseconds > CommandTimeoutMs)
                {
                    poll.Dispose();
                    Fail("tempo esgotado esperando o comando terminar");
                    Finish();
                    return;
                }
                if (Commands.Busy) return;
                poll.Stop();
                Starter.Shared.Run(delegate
                {
                    bool idle = CopyQueue.Instance.WaitIdle(CommandTimeoutMs);
                    try
                    {
                        _form.BeginInvoke((Action)delegate
                        {
                            if (!idle || Commands.Busy) { poll.Start(); return; }   // algo novo começou nesse meio-tempo
                            poll.Dispose();
                            _onBothLoaded = then;
                            _waitLeft = _waitRight = true;
                            _form.LeftPane.Reload();
                            _form.RightPane.Reload();
                        });
                    }
                    catch (InvalidOperationException) { }
                });
            };
            poll.Start();
        }

        static void BothLoaded()
        {
            if (_waitLeft || _waitRight || _onBothLoaded == null) return;
            Action a = _onBothLoaded;
            _onBothLoaded = null;
            a();
        }

        // ------------------------------------------------------------ foto e saída

        static void TakeShot()
        {
            Bitmap bmp;
            try
            {
                _form.Update();
                bmp = new Bitmap(_form.Width, _form.Height);
                _form.DrawToBitmap(bmp, new Rectangle(Point.Empty, _form.Size));
            }
            catch (Exception ex)
            {
                Fail("não foi possível capturar a janela: " + ex.Message);
                Finish();
                return;
            }
            string file = ShotFile;
            // gravar no disco fica fora da thread da interface
            Starter.Shared.Run(delegate
            {
                string error = null;
                try
                {
                    using (bmp)
                    {
                        if (!Directory.Exists(Path.GetDirectoryName(file))) error = "a pasta não existe";
                        else bmp.Save(file, ImageFormat.Png);
                    }
                }
                catch (Exception ex) { error = ex.Message; }
                try
                {
                    _form.BeginInvoke((Action)delegate
                    {
                        if (error != null) Fail("a foto não foi salva em " + file + ": " + error);
                        Finish();
                    });
                }
                catch (InvalidOperationException) { }
            });
        }

        static void Finish()
        {
            if (_finished) return;
            _finished = true;
            if (!Exit || _form.IsDisposed) return;
            if (CloseRules.AskText(Commands.CloseInventory()) != null)
            {
                // ninguém para responder às perguntas de fechar (em andamento, pendências, o prazo): o condutor responde
                // que sim, até a janela fechar, para um roteiro nunca ficar preso
                Out("fim: há algo em andamento ou pendente; respondendo às perguntas de fechar");
                AnswerCloseQuestions();
            }
            _form.Close();
        }

        static void AnswerCloseQuestions()
        {
            After(500, delegate
            {
                if (_form.IsDisposed) return;
                Form dlg = OpenDialog();
                if (dlg != null && dlg.Text == CloseRules.Title)
                {
                    Out("fim: pergunta \"" + dlg.Text + "\" respondida com o botão de sair");
                    dlg.DialogResult = DialogResult.OK;
                }
                AnswerCloseQuestions();
            });
        }

        [DllImport("kernel32.dll")] static extern bool AttachConsole(int pid);
        [DllImport("kernel32.dll")] static extern IntPtr GetStdHandle(int std);

        // Programa de janela: sem a saída redirecionada, escreve no console de quem chamou.
        static void Console(int std)
        {
            IntPtr h = GetStdHandle(std);
            if (h == IntPtr.Zero || h == new IntPtr(-1)) AttachConsole(-1);
        }

        static void Out(string line)
        {
            try
            {
                Console(-11);
                System.Console.Out.WriteLine(line);
                System.Console.Out.Flush();
            }
            catch (Exception) { }
        }

        static bool Fail(string reason)
        {
            ExitCode = 1;
            try
            {
                Console(-12);
                System.Console.Error.WriteLine("PathGridDev: " + reason);
            }
            catch (Exception) { }
            return false;
        }
    }
}
#endif
