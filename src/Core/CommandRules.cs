using System;
using System.Collections.Generic;

namespace PathGrid.Core
{
    // O que os comandos de arquivo decidem antes e depois de agir: se a seleção serve, os padrões salvos e os textos da
    // barra de estado. Sem disco e sem interface, para os testes alcançarem.
    public static class CommandRules
    {
        public const string TextNotInComputer = "Selecione arquivos ou pastas.";
        public const string TextPickItems = "Selecione ao menos um item.";
        public const string TextOtherNotFolder = "Escolha uma pasta no outro painel.";
        public const string TextNoFolder = "Escolha uma pasta primeiro.";

        // activePath "" = Este Computador. null: pode seguir.
        public static string CheckSelection(string activePath, int selected)
        {
            if (string.IsNullOrEmpty(activePath)) return TextNotInComputer;
            if (selected <= 0) return TextPickItems;
            return null;
        }

        // otherNavigating: o outro painel está indo para uma pasta que ainda lista (ela pode nem existir; um erro o levaria
        // para outro lugar). A recarga da mesma pasta (o vigia, Ctrl+R) não conta: um destino que muda o tempo todo
        // recarrega o tempo todo.
        public static string CheckTransfer(string activePath, int selected, string otherPath, bool otherNavigating)
        {
            string s = CheckSelection(activePath, selected);
            if (s != null) return s;
            if (string.IsNullOrEmpty(otherPath)) return TextOtherNotFolder;
            if (otherNavigating) return TextOtherLoading;
            return null;
        }

        public const string TextOtherLoading = "O outro painel ainda está carregando.";
        public const string TextUndoBusy = "A última operação ainda está em andamento.";
        public const string TextUndoing = "Desfazendo...";

        // Um diário só entra no desfazer quando a operação termina; desfazer antes disso pegaria uma operação mais velha.
        // Por isso espera o que vai pôr um diário na pilha logo em seguida: as operações que seguram o desfazer
        // (OpTracker.HoldsUndo: renomear, nova pasta, excluir para a Lixeira, mover no mesmo volume, o trabalho de volta
        // de um desfazer) e os comandos que ainda consultam o destino. Uma cópia na fila, rodando ou pausada não espera.
        // undoing: um desfazer já está em andamento.
        public static string UndoBlocked(bool undoing, bool holdingOps, bool commandsWaiting)
        {
            if (undoing) return TextUndoing;
            return holdingOps || commandsWaiting ? TextUndoBusy : null;
        }

        public static string CheckNewFolder(string activePath)
        {
            return string.IsNullOrEmpty(activePath) ? TextNoFolder : null;
        }

        // ---- padrões salvos (verifyDefault, conflictDefault) ----

        public static ConflictPolicy ParsePolicy(string s)
        {
            switch (s)
            {
                case "Skip": return ConflictPolicy.Skip;
                case "Replace": return ConflictPolicy.Replace;
                case "KeepBoth": return ConflictPolicy.KeepBoth;
                default: return ConflictPolicy.AskAtEnd;
            }
        }

        public static bool ParseVerify(string s)
        {
            return s == "1";
        }

        // Substituir sem Lixeira no destino não pode ser desfeito: só vale escolhido na tela, nunca como padrão silencioso.
        public static ConflictPolicy DefaultPolicy(ConflictPolicy saved, bool destCanRecycle)
        {
            return saved == ConflictPolicy.Replace && !destCanRecycle ? ConflictPolicy.AskAtEnd : saved;
        }

        // Só o Replace salvo precisa perguntar ao destino se ele tem Lixeira.
        public static bool NeedsRecycleCheck(ConflictPolicy saved)
        {
            return saved == ConflictPolicy.Replace;
        }

        // ---- textos ----

        public static string DeleteConfirmText(IList<string> names)
        {
            string what = names.Count == 1 ? "\"" + names[0] + "\"" : Format.Count(names.Count) + " itens";
            return "Excluir " + what + " de forma definitiva? Isso não pode ser desfeito.";
        }

        // Resultado de um trabalho instantâneo (mover no mesmo volume ou excluir para a Lixeira; copiar nunca é). roots:
        // itens pedidos. Cancelado, não se sabe quantos foram: diz só que parou.
        public static string InstantResult(JobKind kind, bool cancelled, int roots, int conflicts, int errors)
        {
            int done = Math.Max(0, roots - conflicts - errors);
            string head;
            if (cancelled) head = "Operação cancelada";
            else if (kind == JobKind.Delete)
            {
                if (done == 0) head = "Nenhum item enviado para a Lixeira";
                else if (done == 1) head = "1 item enviado para a Lixeira";
                else head = Format.Count(done) + " itens enviados para a Lixeira";
            }
            else
            {
                if (done == 0) head = "Nenhum item movido";
                else if (done == 1) head = "Movido 1 item";
                else head = "Movidos " + Format.Count(done) + " itens";
            }
            if (conflicts <= 0 && errors <= 0) return head + ".";
            var parts = new List<string> { head };
            if (conflicts > 0) parts.Add(Format.Count(conflicts) + " em conflito");
            if (errors > 0) parts.Add(Format.Count(errors) + " com erro");
            return string.Join("; ", parts) + ". Veja a fila.";
        }

        public static string OpenFailed(string name, string reason)
        {
            return "Não foi possível abrir " + name + ": " + reason;
        }

        public static string PropertiesFailed(string name, string reason)
        {
            return "Não foi possível abrir as propriedades de " + name + ": " + reason;
        }

        // O shell (ShellExecuteEx) não aceita o prefixo \\?\: o caminho tem de caber em MAX_PATH, com o nulo do fim.
        public static bool TooLongToOpen(string path)
        {
            path = path ?? "";
            if (path.StartsWith(@"\\?\", StringComparison.Ordinal)) path = path.Substring(4);
            return path.Length >= 260;
        }

        public static string TextTooLong(string name)
        {
            return "O caminho de " + name + " passa de 259 caracteres e o Windows não o abre por aqui.";
        }

        // ---- área de transferência ----

        public const string TextNothingToPaste = "Não há arquivos para colar.";
        public const string TextClipboardBusy = "A área de transferência está ocupada. Tente de novo.";
        public const string TextFolderLoading = "Esta pasta ainda está carregando.";

        // "Preferred DropEffect", como o Explorer grava: 2 = mover (recortar), 5 = copiar ou atalho (copiar).
        public static int ClipboardEffect(bool cut)
        {
            return cut ? 2 : 5;
        }

        // Recorte: o bit de mover sem o de copiar. "Copiar ou mover" (3) é cópia: a origem fica.
        public static bool IsCutEffect(int effect)
        {
            return (effect & 2) != 0 && (effect & 1) == 0;
        }

        // lastPastedCut: o número de sequência da área no último recorte já colado. O mesmo recorte de novo (a limpeza
        // falhou, ou ainda não terminou) não é colado outra vez.
        public static bool CutAlreadyPasted(bool cut, uint sequence, uint? lastPastedCut)
        {
            return cut && lastPastedCut.HasValue && lastPastedCut.Value == sequence;
        }

        // Depois de pedir o trabalho do colar: só um recorte cujo trabalho começou esvazia a área.
        public static bool PasteClearsClipboard(bool started, bool cut)
        {
            return started && cut;
        }

        // Colar um recorte na pasta onde os itens já estão não move nada: a área fica como estava.
        public static bool PasteEmptiesClipboard(bool cut, IList<string> sources, string targetDir)
        {
            return cut && !DropIsNoOp(true, sources, targetDir);
        }

        public const string TextClipboardTimeout = "A área de transferência não respondeu. Tente de novo.";
        public const string TextClipboardReadFailed = "Não foi possível ler os arquivos da área de transferência.";
        public const string TextClipboardWriteFailed = "Não foi possível pôr os arquivos na área de transferência.";

        // loading: a pasta do painel ainda lista (ela pode nem existir; um erro levaria o painel para outro lugar).
        public static string CheckPaste(string activePath, bool loading)
        {
            if (string.IsNullOrEmpty(activePath)) return TextNoFolder;
            if (loading) return TextFolderLoading;
            return null;
        }

        public static string ClipboardResult(bool cut, int count)
        {
            if (count == 1) return "1 item " + (cut ? "recortado" : "copiado") + " para a área de transferência.";
            return Format.Count(count) + " itens " + (cut ? "recortados" : "copiados") + " para a área de transferência.";
        }

        // ---- arrastar e soltar ----

        public const int DropNone = 0, DropCopy = 1, DropMove = 2;   // os mesmos valores de DROPEFFECT

        // A raiz de um caminho como texto: "C:" ou "\\servidor\compartilhamento". Sem disco: roda a cada movimento do mouse.
        public static string PathRoot(string path)
        {
            if (string.IsNullOrEmpty(path)) return "";
            if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) path = @"\\" + path.Substring(8);
            else if (path.StartsWith(@"\\?\", StringComparison.Ordinal)) path = path.Substring(4);
            if (path.StartsWith(@"\\", StringComparison.Ordinal))
            {
                int server = path.IndexOf('\\', 2);
                if (server < 0) return path;
                int share = path.IndexOf('\\', server + 1);
                return share < 0 ? path : path.Substring(0, share);
            }
            if (path.Length >= 2 && path[1] == ':') return path.Substring(0, 2);
            return "";
        }

        // Ctrl copia, Shift move; sem tecla, move na mesma raiz e copia entre raízes. canCopy/canMove: o que a origem
        // do arrasto oferece. Sem raiz conhecida, copia (preserva a origem).
        public static int DropEffect(bool ctrl, bool shift, string firstSource, string targetDir, bool canCopy, bool canMove)
        {
            if (ctrl) return canCopy ? DropCopy : DropNone;
            if (shift) return canMove ? DropMove : DropNone;
            string a = PathRoot(firstSource), b = PathRoot(targetDir);
            bool same = a.Length > 0 && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
            int want = same ? DropMove : DropCopy;
            if (want == DropMove) return canMove ? DropMove : canCopy ? DropCopy : DropNone;
            return canCopy ? DropCopy : canMove ? DropMove : DropNone;
        }

        // Mover para a pasta onde todos os itens já estão não faz nada.
        public static bool DropIsNoOp(bool move, IList<string> sources, string targetDir)
        {
            if (!move || sources == null || sources.Count == 0) return false;
            foreach (string s in sources)
                if (!SameDir(PathUtil.Parent(s), targetDir)) return false;
            return true;
        }

        // A linha sob o cursor é um dos itens arrastados: não é destino (soltar uma pasta nela mesma).
        public static bool IsDragged(IList<string> sources, string path)
        {
            if (sources == null || path == null) return false;
            foreach (string s in sources)
                if (SameDir(s, path)) return true;
            return false;
        }

        static bool SameDir(string a, string b)
        {
            return string.Equals((a ?? "").TrimEnd('\\'), (b ?? "").TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
        }

        // ---- edição do nome ----

        // Quantos caracteres do começo do nome ficam selecionados ao entrar na edição: o arquivo sem a extensão.
        public static int EditSelectionLength(string name, bool isDir)
        {
            name = name ?? "";
            if (isDir) return name.Length;
            string stem, ext;
            PathUtil.SplitExt(name, out stem, out ext);
            return stem.Length;
        }

        // Trocar só a caixa das letras é renomear.
        public static bool IsUnchanged(string oldName, string newName)
        {
            return string.Equals(oldName, newName, StringComparison.Ordinal);
        }

        // ---- menu de botão direito ----

        public const string MenuOpen = "open", MenuCut = "cut", MenuCopy = "copy", MenuPaste = "paste",
            MenuRename = "rename", MenuDelete = "delete", MenuNewFolder = "newfolder";
        public const string TextMenuFailed = "O Windows não conseguiu executar o comando do menu.";

        // O comando do programa que toma o lugar do verbo canônico escolhido no menu do Windows, ou null (o Windows
        // executa). Excluir, recortar, copiar e colar passam pelo motor e pelo desfazer; abrir um item só navega no painel.
        public static string MenuRoute(string verb, int items)
        {
            string v = (verb ?? "").Trim().ToLowerInvariant();
            switch (v)
            {
                case MenuCut: case MenuCopy: case MenuPaste: case MenuRename: case MenuDelete: case MenuNewFolder:
                    return v;
                case MenuOpen:
                    return items == 1 ? v : null;   // vários: o Windows abre cada um
            }
            return null;
        }

        // Os itens que entram no menu: só os da pasta do primeiro (o shell monta o menu de uma pasta só). As unidades de
        // "Este Computador" ficam juntas; um compartilhamento de rede tem o servidor como pasta.
        public static List<string> MenuItems(IList<string> paths)
        {
            var list = new List<string>();
            if (paths == null || paths.Count == 0) return list;
            string first = MenuParent(paths[0]);
            foreach (string p in paths)
                if (string.Equals(MenuParent(p), first, StringComparison.OrdinalIgnoreCase)) list.Add(p);
            return list;
        }

        static string MenuParent(string path)
        {
            string parent = PathUtil.Parent(path ?? "").TrimEnd('\\');
            if (parent.Length > 0 || path == null || !path.StartsWith(@"\\", StringComparison.Ordinal)) return parent;
            int server = path.IndexOf('\\', 2);
            return server < 0 ? path : path.Substring(0, server);
        }

        // Colar pelo menu de uma pasta (uma só selecionada) cola dentro dela; senão, na pasta do painel.
        public static string MenuPasteDir(string current, IList<Item> selection)
        {
            if (selection != null && selection.Count == 1 && selection[0].IsDir) return selection[0].Path;
            return current;
        }
    }
}
