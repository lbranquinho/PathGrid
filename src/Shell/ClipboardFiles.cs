using PathGrid.Core;
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using ComDataObject = System.Runtime.InteropServices.ComTypes.IDataObject;

namespace PathGrid.Shell
{
    // Arquivos na área de transferência e no arrastar, no formato que o Explorer grava e lê: FileDrop (HDROP) e
    // "Preferred DropEffect" (4 bytes). Set, TryGet e ClearIf pedem uma thread STA e podem esperar outro programa (a área
    // presa, ou quem gravou demorando a entregar os dados): chame fora da thread da interface.
    // Área presa por outro programa depois das tentativas: ClipboardBusyException. Outra falha (quem gravou morreu ou
    // recusou os dados): outra exceção.
    public static class ClipboardFiles
    {
        const string PreferredDropEffect = "Preferred DropEffect";

        // ticket: o da fila STA. Se o tempo esgotou enquanto a área estava presa, o dono já viu a falha: o que esta
        // chamada gravou tarde é desfeito, para não sobrar um recorte que ele não pediu de novo.
        public static void Set(IList<string> paths, bool cut, StaQueue.Ticket ticket)
        {
            DataObject data = Build(paths);
            data.SetData(PreferredDropEffect, new MemoryStream(BitConverter.GetBytes(CommandRules.ClipboardEffect(cut))));
            Retry(delegate(out ComDataObject d) { d = null; return OleSetClipboard(data); });
            uint mine = GetClipboardSequenceNumber();
            if (ticket != null && ticket.Expired) { ClearIf(mine); return; }
            // os dados ficam na área depois que esta thread terminar
            Retry(delegate(out ComDataObject d) { d = null; return OleFlushClipboard(); });
        }

        // false: não há arquivos na área de transferência.
        public static bool TryGet(out IList<string> paths, out bool cut)
        {
            uint sequence;
            return TryGet(out paths, out cut, out sequence);
        }

        // sequence: o número da área que corresponde ao que foi lido (lido antes e depois; se mudou no meio, lê de novo).
        public static bool TryGet(out IList<string> paths, out bool cut, out uint sequence)
        {
            for (int i = 1; ; i++)
            {
                uint before = GetClipboardSequenceNumber();
                bool found = Read(out paths, out cut);
                sequence = GetClipboardSequenceNumber();
                if (before == sequence || i >= Tuning.ClipboardTries) return found;
            }
        }

        static bool Read(out IList<string> paths, out bool cut)
        {
            paths = null;
            cut = false;
            IDataObject data = new DataObject(Retry(delegate(out ComDataObject d) { return OleGetClipboard(out d); }));
            if (!data.GetDataPresent(DataFormats.FileDrop)) return false;
            var files = data.GetData(DataFormats.FileDrop) as string[];
            // o formato está lá, mas quem gravou não entregou os arquivos
            if (files == null) throw new InvalidDataException("A lista de arquivos da área de transferência não veio.");
            if (files.Length == 0) return false;
            paths = files;
            cut = CommandRules.IsCutEffect(ReadEffect(data));
            return true;
        }

        delegate int OleCall(out ComDataObject data);

        const int CLIPBRD_E_CANT_OPEN = unchecked((int)0x800401D0), CLIPBRD_E_CANT_EMPTY = unchecked((int)0x800401D1),
            CLIPBRD_E_CANT_SET = unchecked((int)0x800401D2), CLIPBRD_E_CANT_CLOSE = unchecked((int)0x800401D4);

        static bool IsBusy(int hr)
        {
            return hr == CLIPBRD_E_CANT_OPEN || hr == CLIPBRD_E_CANT_EMPTY || hr == CLIPBRD_E_CANT_SET || hr == CLIPBRD_E_CANT_CLOSE;
        }

        // Clipboard.GetDataObject, SetDataObject e Clear do WinForms repetem por conta própria (10 × 100 ms) e não
        // separam "presa" de outra falha; aqui a espera é a de Tuning e só a área presa é repetida.
        static ComDataObject Retry(OleCall call)
        {
            Application.OleRequired();
            for (int i = 1; ; i++)
            {
                ComDataObject data;
                int hr = call(out data);
                if (hr >= 0) return data;
                if (!IsBusy(hr)) Marshal.ThrowExceptionForHR(hr);
                if (i >= Tuning.ClipboardTries) throw new ClipboardBusyException(hr);
                Thread.Sleep(Tuning.ClipboardRetryMs);
            }
        }

        // O número que muda a cada vez que alguém grava na área de transferência.
        public static uint Sequence
        {
            get { return GetClipboardSequenceNumber(); }
        }

        // Esvazia a área, mas só se ninguém gravou nela desde sequence (o recorte já colado; não apaga o que veio depois).
        public static void ClearIf(uint sequence)
        {
            Retry(delegate(out ComDataObject d)
            {
                d = null;
                return GetClipboardSequenceNumber() != sequence ? 0 : OleSetClipboard(null);
            });
        }

        // Para DoDragDrop: só FileDrop, que o Explorer, a Área de Trabalho e os outros programas aceitam.
        public static IDataObject ForDrag(IList<string> paths)
        {
            return Build(paths);
        }

        static DataObject Build(IList<string> paths)
        {
            var files = new string[paths.Count];
            paths.CopyTo(files, 0);
            var data = new DataObject();
            data.SetData(DataFormats.FileDrop, true, files);
            return data;
        }

        // Sem o formato ou ilegível: 0 (copiar; a origem fica onde está).
        static int ReadEffect(IDataObject data)
        {
            try
            {
                if (!data.GetDataPresent(PreferredDropEffect)) return 0;
                object o = data.GetData(PreferredDropEffect);
                var s = o as Stream;
                if (s != null)
                {
                    var b = new byte[4];
                    int n = 0, r;
                    while (n < 4 && (r = s.Read(b, n, 4 - n)) > 0) n += r;
                    return n == 4 ? BitConverter.ToInt32(b, 0) : 0;
                }
                var bytes = o as byte[];
                return bytes != null && bytes.Length >= 4 ? BitConverter.ToInt32(bytes, 0) : 0;
            }
            catch (Exception) { return 0; }
        }

        [DllImport("user32.dll")] static extern uint GetClipboardSequenceNumber();
        [DllImport("ole32.dll")] static extern int OleGetClipboard(out ComDataObject data);
        [DllImport("ole32.dll")] static extern int OleSetClipboard(ComDataObject data);
        [DllImport("ole32.dll")] static extern int OleFlushClipboard();
    }

    // Outro programa segurou a área de transferência durante todas as tentativas.
    public sealed class ClipboardBusyException : Exception
    {
        public ClipboardBusyException(int hr) : base("Área de transferência ocupada (0x" + hr.ToString("X8") + ").") { HResult = hr; }
    }
}
