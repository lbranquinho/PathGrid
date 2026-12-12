using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Threading;

namespace PathGrid.Core
{
    // A pausa de um trabalho. A cópia passa por Wait antes de cada bloco.
    public sealed class PauseGate
    {
        // ManualResetEventSlim só cria um handle do sistema se alguém pedir WaitHandle; usado assim não há o que soltar.
        readonly ManualResetEventSlim _open = new ManualResetEventSlim(true);

        public void Pause() { _open.Reset(); }
        public void Resume() { _open.Set(); }
        public bool IsPaused { get { return !_open.IsSet; } }

        // Sem pausa, volta na hora. Pausado, espera o Resume; se ct for cancelado durante a espera, lança OperationCanceledException.
        public void Wait(CancellationToken ct)
        {
            if (!_open.IsSet) _open.Wait(ct);
        }
    }

    public sealed class VerifyException : IOException
    {
        public VerifyException() : base("A cópia não confere com a origem.") { }
    }

    // O arquivo do destino mudou entre a decisão de substituir e a troca de nome: nada foi substituído.
    public sealed class DestinationChangedException : IOException
    {
        public DestinationChangedException(string destPath)
            : base("O arquivo do destino mudou durante a cópia e não foi substituído. (" + destPath + ")") { }
    }

    public static class Transfer
    {
        // Copia um arquivo e registra no diário (Created ou Replaced). Devolve os bytes copiados.
        // Quem chama garante que a pasta de destino existe. A cópia ou termina por inteiro, ou deixa o destino como estava,
        // sem temporário e sem entrada no diário; onBytes e journal podem ser null. readAhead: a origem é SSD e aguenta
        // vários pedidos de leitura ao mesmo tempo (ver ILocation.OpenRead). onTemp (pode ser null): o temporário, e se ele
        // ficou no disco porque nem o Abort conseguiu apagá-lo (dispositivo que sumiu); false quando saiu ou virou o final.
        // seen (pode ser null): o arquivo que estava no destino quando se decidiu substituir. Se na hora da troca o que
        // está lá já é outro (outra janela ou outro programa gravou no meio), nada é substituído: DestinationChangedException.
        public static long CopyFile(ILocation src, Item item, ILocation dst, string destPath, bool replaceExisting, bool verify, bool durable,
                                    PauseGate gate, CancellationToken ct, Action<int> onBytes, Journal journal, bool readAhead = false,
                                     Action<string, bool> onTemp = null, Action<string, string, string> onWriting = null,
                                     Action<string> onSourceId = null, Item seen = null)
        {
            // Num aparelho o arquivo só passa a existir com o Commit: não há temporário para a conferência reler.
            if (verify && !DeviceRules.CanVerify(destPath)) verify = false;
            Checkpoint(gate, ct);
            IReader reader = null;
            IWriter writer = null;
            bool committed = false;
            try
            {
                reader = src.OpenRead(item.Path, item.Size, false, readAhead);
                if (onSourceId != null)
                {
                    var opened = reader as IIdentified;
                    try { onSourceId(opened == null ? null : opened.Id); }
                    catch (Exception) { }
                }
                // onWriting(destino, temporário, identidade): onde o gravador escolhe o nome na hora, o nome chega antes
                // de o arquivo existir (identidade null), e de novo com a identidade depois de criado.
                var announcer = dst as ITempAnnouncer;
                if (announcer != null && onWriting != null)
                    writer = announcer.OpenWrite(destPath, item.Size, delegate(string temp)
                    {
                        try { onWriting(destPath, temp, null); }
                        catch (Exception) { }
                    });
                else writer = dst.OpenWrite(destPath, item.Size);
                if (onWriting != null)
                {
                    var made = writer as IIdentified;
                    try { onWriting(destPath, writer.TempPath, made == null ? null : made.Id); }
                    catch (Exception) { }   // instrumentação do fechamento não pode interromper a cópia
                }
                XxHash64 hash = verify ? new XxHash64() : null;

                // item.Size só escolhe o caminho (um link simbólico informa 0): quem diz onde o arquivo acaba é o leitor.
                long total = item.Size >= Tuning.LargeFile
                    ? CopyWithReaderThread(reader, writer, hash, gate, ct, onBytes)
                    : CopyInline(reader, writer, hash, gate, ct, onBytes);

                // Sem conferência e sem durable não há descarga por arquivo.
                writer.Close(verify || durable);
                if (verify) VerifyTemp(dst, writer.TempPath, total, hash.Digest(), gate, ct);

                // Último ponto em que cancelar ainda deixa o destino intocado: daqui em diante a cópia vai até o fim.
                ct.ThrowIfCancellationRequested();
                string token;
                JournalKind kind = GiveFinalName(dst, writer, item, destPath, replaceExisting, seen, journal, out token);
                committed = true;
                if (onTemp != null)
                    try { onTemp(writer.TempPath, false); }
                    catch (Exception) { }   // entre o nome final e o diário nada pode lançar

                if (journal != null) journal.Add(Entry(dst, kind, destPath, token, total, item));
                return total;
            }
            catch
            {
                // Vale para qualquer exceção (acesso negado não é IOException). Se o Abort também falhar, quem sobe é a
                // falha original, que é a que explica o que houve.
                if (writer != null && !committed)
                {
                    bool left = false;
                    try { writer.Abort(); }
                    catch (Exception) { left = true; }
                    if (onTemp != null)
                        try { onTemp(writer.TempPath, left); }
                        catch (Exception) { }
                }
                throw;
            }
            finally
            {
                if (reader != null) reader.Dispose();
                if (writer != null) writer.Dispose();
            }
        }

        static void Checkpoint(PauseGate gate, CancellationToken ct)
        {
            gate.Wait(ct);
            ct.ThrowIfCancellationRequested();
        }

        // Leitura na thread de quem chama: o cancelamento chega também a um Read preso no dispositivo. O retorno de
        // chamada roda na thread que cancelou (pode ser a da interface): Cancel só faz pedidos ao sistema, sem esperar,
        // e uma falha dele não pode subir para quem cancelou.
        static CancellationTokenRegistration CancelReadOn(CancellationToken ct, IReader reader)
        {
            return ct.Register(delegate
            {
                try { reader.Cancel(); }
                catch (Exception) { }
            });
        }

        // O leitor cancelado lança OperationCanceledException; com o cancelamento do trabalho, é o token dele que sobe.
        static int ReadOrCancelled(IReader reader, Block b, CancellationToken ct)
        {
            try { return reader.Read(b); }
            catch (OperationCanceledException)
            {
                ct.ThrowIfCancellationRequested();
                throw;
            }
        }

        // Arquivo menor que Tuning.LargeFile: lê e grava na thread de quem chamou. Uma thread por arquivo pequeno custaria
        // mais que a própria cópia.
        static long CopyInline(IReader reader, IWriter writer, XxHash64 hash, PauseGate gate, CancellationToken ct, Action<int> onBytes)
        {
            long total = 0;
            Block b = BlockPool.Rent();
            try
            {
                using (CancelReadOn(ct, reader))
                {
                    for (;;)
                    {
                        Checkpoint(gate, ct);
                        int n = ReadOrCancelled(reader, b, ct);
                        if (n == 0) break;
                        if (hash != null) hash.Append(b.Ptr, n);
                        writer.Write(b);
                        total += n;
                        if (onBytes != null) onBytes(n);
                    }
                }
            }
            finally { BlockPool.Return(b); }   // Read já voltou: o sistema não tem mais este bloco
            return total;
        }

        // Arquivo grande: uma thread lê adiante e enfileira até Tuning.PipelineBlocks blocos; a thread de quem chamou grava.
        // Cada bloco chega ao gravador inteiro e na ordem em que foi lido (a gravação sem cache só aceita o último incompleto).
        static long CopyWithReaderThread(IReader reader, IWriter writer, XxHash64 hash, PauseGate gate, CancellationToken ct, Action<int> onBytes)
        {
            long total = 0;
            Exception readError = null;
            var queue = new BlockingCollection<Block>(Tuning.PipelineBlocks);
            CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            CancellationToken stopToken = stop.Token;
            var thread = new Thread(delegate()
            {
                try
                {
                    for (;;)
                    {
                        Checkpoint(gate, stopToken);
                        Block b = BlockPool.Rent();
                        bool queued = false;
                        try
                        {
                            int n = reader.Read(b);
                            if (n == 0) break;
                            if (hash != null) hash.Append(b.Ptr, n);
                            queue.Add(b, stopToken);   // espera vaga na fila
                            queued = true;
                        }
                        finally { if (!queued) BlockPool.Return(b); }
                    }
                }
                catch (Exception ex) { readError = ex; }   // relançada na thread de quem chamou
                finally { queue.CompleteAdding(); }
            });
            thread.IsBackground = true;
            thread.Name = "pg-leitor";

            bool started = false, drained = false;
            try
            {
                thread.Start();
                started = true;
                for (;;)
                {
                    Block b;
                    if (!queue.TryTake(out b, Timeout.Infinite, ct))   // o leitor terminou e a fila esvaziou
                    {
                        drained = true;
                        break;
                    }
                    int n = b.Count;
                    try
                    {
                        Checkpoint(gate, ct);
                        writer.Write(b);
                    }
                    finally { BlockPool.Return(b); }
                    total += n;
                    if (onBytes != null) onBytes(n);
                }
            }
            finally
            {
                // Qualquer que seja a saída: o leitor para, a thread termina e o que sobrou na fila volta para o pool.
                // Nesta ordem: a thread pode estar presa num Read que nenhum token alcança (dispositivo que não responde),
                // então a leitura é cancelada antes do Join; o bloco dela só volta ao pool depois que o Read voltou, dentro
                // da própria thread, e os buffers do leitor só no Dispose, depois daqui.
                stop.Cancel();
                if (started && !drained) reader.Cancel();
                if (started) thread.Join();
                Block rest;
                while (queue.TryTake(out rest)) BlockPool.Return(rest);
                queue.Dispose();
                stop.Dispose();
            }

            if (readError != null)
            {
                ct.ThrowIfCancellationRequested();   // o cancelamento chegou primeiro ao leitor
                ExceptionDispatchInfo.Capture(readError).Throw();
            }
            return total;
        }

        // Relê o temporário sem o cache do Windows e compara com o resumo dos blocos lidos da origem.
        static void VerifyTemp(ILocation dst, string tempPath, long size, ulong expected, PauseGate gate, CancellationToken ct)
        {
            var hash = new XxHash64();
            long read = 0;
            Block b = BlockPool.Rent();
            try
            {
                using (IReader r = dst.OpenRead(tempPath, size, true))
                using (CancelReadOn(ct, r))
                {
                    for (;;)
                    {
                        Checkpoint(gate, ct);
                        int n = ReadOrCancelled(r, b, ct);
                        if (n == 0) break;
                        hash.Append(b.Ptr, n);
                        read += n;
                    }
                }
            }
            finally { BlockPool.Return(b); }
            if (read != size || hash.Digest() != expected) throw new VerifyException();
        }

        // Dá o nome final ao temporário, já completo (e conferido). Só aqui o arquivo que existia no destino é tocado.
        static JournalKind GiveFinalName(ILocation dst, IWriter writer, Item item, string destPath, bool replaceExisting, Item seen,
                                         Journal journal, out string token)
        {
            token = null;
            Item old = replaceExisting ? dst.Stat(destPath) : null;
            // Substituir vale para o arquivo que foi visto na decisão. A cópia pode ter levado minutos: se outro gravou o
            // mesmo destino nesse meio-tempo, trocar agora apagaria o arquivo dele sem ninguém ter visto.
            if (old != null && !old.IsDir && seen != null && (old.Size != seen.Size || old.ModifiedUtc != seen.ModifiedUtc))
                throw new DestinationChangedException(destPath);
            if (old == null || old.IsDir)
            {
                // Nada a substituir. Se houver algo no destino (não era para substituir, é uma pasta ou apareceu agora),
                // o Commit recusa e o que está lá fica como está.
                writer.Commit(item, false);
                return JournalKind.Created;
            }
            if (!dst.CanRecycle(destPath))
            {
                writer.Commit(item, true);
                return JournalKind.Replaced;
            }

            string sent = dst.Recycle(new List<string> { destPath })[0];
            if (sent == RecycleBin.NotDeleted) throw new IOException("Não foi possível enviar o arquivo antigo para a Lixeira.");
            try { writer.Commit(item, false); }
            catch (Exception ex)
            {
                // O antigo já saiu do lugar e o novo não entrou: devolve o antigo, para o destino ficar como estava.
                // Se nem isso der certo, ele continua na Lixeira e a falha sobe dizendo isso.
                if (sent != null && !TryRestore(dst, sent, destPath))
                {
                    // É a única coisa que esta cópia mudou: vai para o diário, para o desfazer conseguir trazê-lo de volta.
                    if (journal != null) journal.Add(new JournalEntry { Kind = JournalKind.Recycled, Path = destPath, RecycleToken = sent });
                    throw OldFileLeftInBin(ex);
                }
                throw;
            }
            token = sent;   // null: o antigo foi apagado sem passar pela Lixeira
            return JournalKind.Replaced;
        }

        static bool TryRestore(ILocation dst, string token, string destPath)
        {
            try
            {
                dst.Restore(token, destPath);
                return true;
            }
            catch (Exception) { return false; }
        }

        // A falha do Commit, com o aviso de onde o arquivo antigo ficou; a original vai por dentro.
        // Acesso negado continua sendo UnauthorizedAccessException, que é como quem chama o reconhece; o resto sobe como IOException.
        static Exception OldFileLeftInBin(Exception commitError)
        {
            string message = commitError.Message + " O arquivo antigo está na Lixeira.";
            if (commitError is UnauthorizedAccessException) return new UnauthorizedAccessException(message, commitError);
            return new IOException(message, commitError);
        }

        static JournalEntry Entry(ILocation dst, JournalKind kind, string destPath, string token, long size, Item source)
        {
            var e = new JournalEntry { Kind = kind, Path = destPath, RecycleToken = token, Size = size, ModifiedUtc = source.ModifiedUtc };
            // O desfazer compara com esta mesma consulta, então vale o que o destino informa (ele pode arredondar a data).
            // A cópia já está feita: se a consulta falhar, ficam o tamanho copiado e a data da origem, e a cópia não vira erro.
            try
            {
                Item now = dst.Stat(destPath);
                if (now != null)
                {
                    e.Size = now.Size;
                    e.ModifiedUtc = now.ModifiedUtc;
                }
            }
            catch (Exception) { }
            return e;
        }
    }
}
