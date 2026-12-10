using System;
using System.Collections.Generic;
using System.Threading;

namespace PathGrid.Core
{
    public enum DeviceKind { Shared, Exclusive }

    public interface IReader : IDisposable
    {
        int Read(Block b);          // enche b desde o início; devolve b.Count; 0 = fim
        // Chamado de outra thread enquanto Read pode estar presa no dispositivo: a leitura em andamento e as seguintes
        // terminam logo com OperationCanceledException, nunca com um bloco cortado. Depois do Dispose não faz nada.
        void Cancel();
    }

    public interface IWriter : IDisposable
    {
        string TempPath { get; }
        void Write(Block b);
        void Close(bool flush);                         // termina a gravação; com flush, só volta com os dados no disco; TempPath fica legível
        void Commit(Item source, bool replaceExisting); // aplica datas e atributos de source e renomeia para o nome final
        void Abort();                                   // apaga o temporário
    }

    // Leitor: a identidade do arquivo que ele abriu. Gravador: a do temporário que ele criou. No formato de
    // ILocation.FileId; null quando não dá para saber.
    public interface IIdentified
    {
        string Id { get; }
    }

    // Local que apaga conferindo o que está apagando.
    public interface IIdentityDelete
    {
        // Apaga o item do caminho só se ele for o da identidade e, com size >= 0, tiver esse tamanho. false: ali há
        // outro item, e nada foi tocado. true: saiu, ou já não existia.
        bool DeleteIfSame(string path, string id, long size);
        // Onde a pasta fica de verdade agora (junções e unidades seguidas). null: não dá para saber.
        string DeletePlace(string dir);
        // Como ILocation.DeletePermanent, mas só se a pasta do item ainda fica em place; senão lança sem apagar nada.
        void DeletePermanent(string path, string place, Action checkpoint, Action<string> deleted);
    }

    // Local cujo gravador escolhe o nome do temporário na hora: reserving recebe cada nome antes de o arquivo ser
    // criado, para quem acompanha o trabalho nunca ficar sem saber de um temporário que já existe.
    public interface ITempAnnouncer
    {
        IWriter OpenWrite(string finalPath, long sizeHint, Action<string> reserving);
    }

    public interface ILocation
    {
        void List(string dir, Action<IList<Item>> onChunk, CancellationToken ct);
        Item Stat(string path);                         // null se não existe
        // noCache: leitura sem o cache do Windows (conferência). readAhead: a origem aguenta vários pedidos ao mesmo tempo
        // (SSD); o local pode então ler à frente um arquivo grande. Num disco que não é SSD fica false.
        IReader OpenRead(string path, long sizeHint, bool noCache, bool readAhead = false);
        IWriter OpenWrite(string finalPath, long sizeHint);
        void CreateDir(string path);                    // cria os pais; não falha se já existe
        void Rename(string path, string newPath);       // falha se newPath existe
        void DeletePermanent(string path);              // arquivo ou pasta inteira
        // O mesmo, item por item: checkpoint roda antes de cada item de dentro da pasta e pode lançar (pausa ou
        // cancelamento); então a exclusão para ali, o que já saiu saiu de vez e o resto, com a pasta, continua no disco.
        // deleted recebe cada item de fato apagado (arquivo, link ou pasta que esvaziou). Os dois podem ser null.
        void DeletePermanent(string path, Action checkpoint, Action<string> deleted);
        // Remove a pasta só se estiver vazia; nunca apaga o que há dentro. Com algo dentro, lança IOException com
        // HResult 0x80070091 (ERROR_DIR_NOT_EMPTY) e a pasta fica. Pasta que já não existe não é falha.
        void RemoveEmptyDir(string path);
        // Identidade do arquivo ou da pasta: igual para dois caminhos exatamente quando eles chegam ao mesmo item
        // (unidade criada com subst, unidade de rede mapeada, junção). null quando não dá para saber.
        string FileId(string path);
        // O caminho de verdade do item, com junções, links e unidades criadas com subst já resolvidos. null quando não dá
        // para saber (o item não existe, o dispositivo não responde).
        string RealPath(string path);
        bool CanRecycle(string path);
        // Um resultado por caminho, na mesma ordem: o token para Restore; null onde o item foi apagado sem ir para a Lixeira;
        // "" (RecycleBin.NotDeleted) onde o item continua no disco.
        IList<string> Recycle(IList<string> paths);
        void Restore(string token, string originalPath);
        long FreeSpace(string path);                    // -1 = desconhecido
        bool SameVolume(string a, string b);
        // O volume do caminho (o ponto de montagem: "E:\" ou uma pasta onde outro volume está montado). Sem abrir
        // o dispositivo: a fila pergunta uma vez por pasta e guarda DeviceKey e KindOf por volume, dentro da classificação de
        // um trabalho. null se não der.
        string VolumeOf(string path);
        string DeviceKey(string path);
        DeviceKind KindOf(string path);
        bool IsOnline(string path);
    }
}
