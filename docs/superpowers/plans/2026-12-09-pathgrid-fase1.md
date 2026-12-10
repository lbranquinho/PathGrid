# PathGrid — Fase 1 (núcleo) — Plano de implementação

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Entregar o PathGrid usável no dia a dia abrindo o `.exe` à mão: dois painéis, operações básicas, motor de cópia com fila, conflitos no fim, mover seguro, conferir cópia e desfazer com Ctrl+Z.

**Architecture:** Quatro camadas com dependência só para baixo: `App` → `UI` → `Shell` → `Core`. O `Core` não tem interface e é escrito com teste primeiro; painéis e motor só falam com a interface `ILocation`, nunca direto com o disco. A fila (`CopyQueue`) é um serviço único do processo e a interface consulta o estado dos trabalhos num temporizador. Diferença em relação à seção 7 do design: a Lixeira fica no `Core`, e não no `Shell`, porque `FsLocation` depende dela e os testes compilam só o `Core`.

**Tech Stack:** C# 5, .NET Framework 4.8, WinForms, `csc.exe` de `%WINDIR%\Microsoft.NET\Framework64\v4.0.30319`, P/Invoke e COM declarados no próprio código. Sem NuGet.

**Spec:** `docs/superpowers/specs/2026-12-09-pathgrid-design.md` (seções 6, 7, 8.1 a 8.3, 8.7, 10, 11, Apêndice A). Este plano cobre só a fase 1 da seção 9.

## Global Constraints

- Raiz do projeto: `a pasta do projeto`. Todos os caminhos abaixo são relativos a ela.
- C# 5 apenas: sem interpolação de string, sem `?.`, sem `nameof`, sem membros com corpo de expressão. `async/await` e `Task` são permitidos.
- Nenhuma dependência externa, nenhum pacote, nenhuma ferramenta a instalar.
- Namespaces: `PathGrid.Core`, `PathGrid.Shell`, `PathGrid.UI`, `PathGrid` (App). `Core` não referencia `System.Windows.Forms` nem `System.Drawing`.
- Toda chamada nativa de arquivo usa o caminho longo (`PathUtil.Long`), para funcionar acima de 260 caracteres.
- Texto da interface em português do Brasil. Números no formato pt-BR (`1.900`, `2,1 MB`).
- Manifesto `asInvoker`: o programa não pede administrador.
- A thread da interface nunca faz E/S de disco.
- Nada pode ler o conteúdo de um arquivo com a marca `ItemFlags.CloudOnly`, exceto quando o usuário copia ou abre esse arquivo.
- Constantes de ajuste ficam só em `src/Core/Tuning.cs`.
- Compilar: `cmd /c build.cmd`. Testar: `cmd /c build.cmd test` (termina com `ALL PASS (N)` e código 0). Um teste só: `bin\PathGridTests.exe NomeDoTeste`.
- Commits locais, em português, um por tarefa, terminando com a linha `Co-Authored-By: Claude Fable 5.2 <noreply@anthropic.com>`. Sem remoto, sem push.
- Versão `0.1.0` em `src/App/AssemblyInfo.cs`.

## Review Focus

Entradas que o design implica e que mais provavelmente pegam o usuário. Cada linha tem um teste na tarefa dona do código.

1. **Copiar para a própria pasta ou para dentro de si mesma** (os dois painéis na mesma pasta e `F5`; arrastar uma pasta para uma subpasta dela). Esperado: na mesma pasta vira `nome (2)`; para dentro de si mesma é erro do item, sem recursão infinita. Teste na Tarefa 9.
2. **Disco de destino enche no meio de uma gravação** (outro programa ocupou o espaço, ou o local não informa o espaço livre). Esperado: o temporário é apagado, o trabalho pausa com aviso, e não gera um erro por arquivo restante. Teste na Tarefa 9.
3. **A pasta ou a unidade some com o painel aberto** (pendrive removido, pasta apagada por fora). Esperado: o painel sobe para a pasta existente mais próxima ou para "Este Computador", sem travar. Teste na Tarefa 2 (`PathUtil.NearestExisting`) e uso na Tarefa 18.
4. **Arquivo somente leitura** no destino ao substituir, ou na origem ao mover. Esperado: substitui e apaga normalmente. Testes nas Tarefas 3 e 4.
5. **Arquivo de zero bytes e pasta vazia.** Esperado: são criados no destino. Testes nas Tarefas 4 e 9.

---

## Estrutura de arquivos

```
build.cmd  app.manifest  .gitignore
assets\pathgrid.ico            tools\make-icon.ps1
src\App\Program.cs  AssemblyInfo.cs  DevDriver.cs
src\Core\Tuning.cs  Item.cs  Block.cs  ILocation.cs  PathUtil.cs  Format.cs
src\Core\Native.cs                (P/Invoke de arquivo e disco)
src\Core\FsLocation.cs  FsIo.cs   (leitor e gravador)
src\Core\Disks.cs  UsbSpeed.cs  RecycleBin.cs  XxHash64.cs
src\Core\ConflictRules.cs  Journal.cs  Transfer.cs  Job.cs  Scanner.cs
src\Core\CopyQueue.cs  InstantOps.cs  UndoStack.cs  Settings.cs  Log.cs
src\Core\ListModel.cs  Roots.cs
src\Shell\Icons.cs  ShellOpen.cs  ClipboardFiles.cs  ShellMenu.cs
src\UI\Theme.cs  Controls.cs  MainForm.cs  Pane.cs  AddressBar.cs  FileList.cs
src\UI\QueuePanel.cs  Commands.cs  Dialogs.cs
tests\Runner.cs  MemLocation.cs  PathTests.cs  FsTests.cs  IoTests.cs  DiskTests.cs
tests\RecycleTests.cs  RulesTests.cs  TransferTests.cs  JobTests.cs  QueueTests.cs
tests\UndoTests.cs  SettingsTests.cs  ModelTests.cs
bench\Bench.cs
docs\TESTES-FASE1.md  docs\METAS-FASE1.md
```

Os testes ficam todos na classe `public static partial class Cases` (um arquivo por área), executada por reflexão em `tests\Runner.cs`.

---

## Bloco A — Base

### Task 1: Esqueleto do projeto

**Files:**
- Create: `build.cmd`, `app.manifest`, `.gitignore`, `tools\make-icon.ps1`, `assets\pathgrid.ico`, `src\App\Program.cs`, `src\App\AssemblyInfo.cs`, `src\Core\Tuning.cs`, `tests\Runner.cs`

**Interfaces:**
- Produces: alvos `build.cmd` (padrão → `bin\PathGrid.exe`), `test` (→ `bin\PathGridTests.exe`, executa), `dev` (→ `bin\PathGridDev.exe`, com `/define:DEV`), `bench` (→ `bin\PathGridBench.exe`). `static class T { True(bool, string); Eq(object esperado, object obtido, string); Throws<TEx>(Action, string); string TempDir() }` em `tests\Runner.cs`; `TempDir()` cria uma pasta nova em `%TEMP%\PathGridTests_<guid>` e a apaga no fim da execução. `T.Eq` compara números pelo valor (um `int` 5 é igual a um `long` 5) e o resto por `Equals`; a mensagem de falha mostra o esperado e o obtido.
- Produces: `static class Tuning` com `LargeFile = 16 * 1024 * 1024`, `Block = 1024 * 1024`, `PipelineBlocks = 8`, `SmallFile = 1024 * 1024`, `SmallParallel = 4`, `SharedLimit = 3`, `IdenticalToleranceSeconds = 2`, `UndoMax = 20`, `InstantDeleteMax = 20`, `ListChunk = 512`, `RecycleBatch = 200`, `TempSuffix = ".~pg.tmp"`.

- [ ] **Step 1:** O repositório já existe, no ramo `fase-1`. Conferir que o `.gitignore` tem `bin/`, `.superpowers/`, `*.user`, `.vs/`.
- [ ] **Step 2:** Escrever `build.cmd` no padrão de `BranksOptimizer\build.cmd`, com:

```
set FW=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319
set REFS=/r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:"%FW%\System.Web.Extensions.dll" /r:Microsoft.CSharp.dll
set OPTS=/nologo /platform:x64 /optimize+ /debug- /unsafe /nowarn:1591,0649,0169,0414 /utf8output /codepage:65001
set CORE_REFS=/r:System.dll /r:System.Core.dll /r:"%FW%\System.Web.Extensions.dll" /r:Microsoft.CSharp.dll
padrão e dev chamam "%FW%\csc.exe" %OPTS% %REFS%; test e bench chamam com %CORE_REFS% no lugar de %REFS%
(sem WinForms nem Drawing, para o compilador garantir a regra do Core); e mais:
padrão: /target:winexe /out:bin\PathGrid.exe /win32manifest:app.manifest /win32icon:assets\pathgrid.ico /resource:assets\pathgrid.ico,pathgrid.ico /recurse:src\*.cs
test:   /target:exe /out:bin\PathGridTests.exe /recurse:src\Core\*.cs /recurse:tests\*.cs   e depois  bin\PathGridTests.exe %2 %3 %4
dev:    igual ao padrão, com /define:DEV e /out:bin\PathGridDev.exe
bench:  /target:exe /out:bin\PathGridBench.exe /recurse:src\Core\*.cs /recurse:bench\*.cs
```

- [ ] **Step 3:** `app.manifest` copiado de `BranksOptimizer\app.manifest`, trocando o nome para `PathGrid` e `requireAdministrator` por `asInvoker`.
- [ ] **Step 4:** `tools\make-icon.ps1` gera `assets\pathgrid.ico` com tamanhos 16, 24, 32, 48 e 256: quadrado arredondado azul `#2F6FED` com dois retângulos brancos lado a lado. Rodar e conferir que o arquivo existe.
- [ ] **Step 5:** `tests\Runner.cs` no padrão de `BranksOptimizer\tests\Tests.cs` (reflexão sobre `Cases`, `PASS`/`FAIL` por método, `ALL PASS (N)`, código de saída). Incluir o teste `Smoke_Tuning_TempSuffix` com `T.Eq(".~pg.tmp", Tuning.TempSuffix, "sufixo")`.
- [ ] **Step 6:** `Program.cs` abre um `Form` vazio com o título `PathGrid`.
- [ ] **Step 7:** Rodar `cmd /c build.cmd` e `cmd /c build.cmd test`. Esperado: `OK: bin\PathGrid.exe` e `ALL PASS (1)`.
- [ ] **Step 8:** Commit `chore: esqueleto do projeto, build e executor de testes`.

### Task 2: Tipos do Core, caminhos e provedor falso

**Files:**
- Create: `src\Core\Item.cs`, `src\Core\Block.cs`, `src\Core\ILocation.cs`, `src\Core\PathUtil.cs`, `src\Core\Format.cs`, `tests\MemLocation.cs`, `tests\PathTests.cs`

**Interfaces:**
- Produces:

```csharp
[Flags] public enum ItemFlags { None = 0, Directory = 1, Hidden = 2, System = 4, ReadOnly = 8, CloudOnly = 16, DirLink = 32 }
public sealed class Item { public string Name, Path; public long Size; public DateTime ModifiedUtc, CreatedUtc; public ItemFlags Flags; public bool IsDir { get; } }

public sealed class Block { public IntPtr Ptr; public int Capacity; public int Count; }
public static class BlockPool { public static Block Rent(); public static void Return(Block b); }  // VirtualAlloc, Capacity = Tuning.Block

public enum DeviceKind { Shared, Exclusive }
public interface IReader : IDisposable { int Read(Block b); }          // enche b desde o início; devolve b.Count; 0 = fim
public interface IWriter : IDisposable {
    string TempPath { get; }
    void Write(Block b);
    void Close(bool flush);                        // termina a gravação; com flush, só volta com os dados no disco; TempPath fica legível
    void Commit(Item source, bool replaceExisting); // aplica datas e atributos de source e renomeia para o nome final
    void Abort();                                  // apaga o temporário
}
public interface ILocation {
    void List(string dir, Action<IList<Item>> onChunk, CancellationToken ct);
    Item Stat(string path);                        // null se não existe
    IReader OpenRead(string path, long sizeHint, bool noCache);   // noCache: leitura sem o cache do Windows (conferência)
    IWriter OpenWrite(string finalPath, long sizeHint);
    void CreateDir(string path);                   // cria os pais; não falha se já existe
    void Rename(string path, string newPath);      // falha se newPath existe
    void DeletePermanent(string path);             // arquivo ou pasta inteira
    bool CanRecycle(string path);
    IList<string> Recycle(IList<string> paths);    // um token por caminho, na mesma ordem; null onde o item foi apagado sem ir para a Lixeira; "" onde o item continua no disco
    void Restore(string token, string originalPath);
    long FreeSpace(string path);                   // -1 = desconhecido
    bool SameVolume(string a, string b);
    string DeviceKey(string path);
    DeviceKind KindOf(string path);
    bool IsOnline(string path);
}
public static class PathUtil {
    public static string Combine(string dir, string name);
    public static string Parent(string path);      // "" para a raiz de uma unidade
    public static string Name(string path);
    public static string Long(string path);        // \\?\C:\...  e  \\?\UNC\servidor\...
    public static bool IsSameOrInside(string path, string dir);   // sem diferenciar maiúsculas
    public static void SplitExt(string name, out string stem, out string ext);
    public static string KeepBothName(string name, Func<string, bool> exists);
    public static string NearestExisting(ILocation loc, string path);  // "" se nada existe
}
public static class Format { public static string Size(long bytes); public static string Speed(double bytesPerSec); public static string Eta(double seconds); public static string Count(long n); }
```

- Produces (testes): `MemLocation : ILocation` em memória, com `AddFile(path, byte[] data, DateTime mUtc)`, `AddDir(path)`, `byte[] Read(path)`, e ganchos `Kind` (por raiz), `Capacity` (bytes; lança `IOException` com `HResult` de disco cheio ao passar), `FreeSpaceUnknown` (`FreeSpace` devolve -1), `Offline` (por raiz: `IsOnline` devolve falso e toda operação lança `IOException`), `FailRead(path)`, `CorruptWrite(path)` (grava um byte trocado), `RecycleSupported`, `ListDelayMs`, `WriteDelayMs`, e os contadores `WriteCount` (arquivos confirmados) e `MaxConcurrentWrites` (pico de gravadores abertos ao mesmo tempo). `Recycle` move o item para uma área interna e `Restore` o devolve.

- [ ] **Step 1: Testes** em `tests\PathTests.cs`:

```csharp
public static void Path_KeepBothName_AddsCounter() {
    var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "a.txt", "a (2).txt" };
    T.Eq("a (3).txt", PathUtil.KeepBothName("a.txt", taken.Contains), "contador");
    T.Eq("pasta (2)", PathUtil.KeepBothName("pasta", n => n == "pasta"), "sem extensão");
    T.Eq(".gitignore (2)", PathUtil.KeepBothName(".gitignore", n => n == ".gitignore"), "só extensão");
}
public static void Path_Long_PrefixesDriveAndUnc() {
    T.Eq(@"\\?\C:\a\b", PathUtil.Long(@"C:\a\b"), "unidade");
    T.Eq(@"\\?\UNC\srv\share\x", PathUtil.Long(@"\\srv\share\x"), "rede");
    T.Eq(@"\\?\C:\a", PathUtil.Long(@"\\?\C:\a"), "já prefixado");
}
public static void Path_IsSameOrInside() {
    T.True(PathUtil.IsSameOrInside(@"C:\A\b", @"c:\a"), "dentro");
    T.True(PathUtil.IsSameOrInside(@"C:\a", @"C:\a"), "igual");
    T.True(!PathUtil.IsSameOrInside(@"C:\ab", @"C:\a"), "prefixo de nome não conta");
}
public static void Path_Parent_OfDriveRoot_IsEmpty() { T.Eq("", PathUtil.Parent(@"C:\"), "raiz"); T.Eq(@"C:\", PathUtil.Parent(@"C:\a"), "primeiro nível"); }
public static void Path_NearestExisting_ClimbsToParentOrRoot() {
    var m = new MemLocation(); m.AddDir(@"X:\a");
    T.Eq(@"X:\a", PathUtil.NearestExisting(m, @"X:\a\b\c"), "sobe até existir");
    T.Eq("", PathUtil.NearestExisting(m, @"Y:\sumiu"), "unidade sumiu");
}
public static void Format_PtBr() {
    T.Eq("897 MB", Format.Size(897L * 1024 * 1024), "MB inteiro");
    T.Eq("2,1 MB", Format.Size(2202010), "uma casa abaixo de 10");
    T.Eq("1,6 GB", Format.Size(1717986918), "GB");
    T.Eq("0 B", Format.Size(0), "zero");
    T.Eq("34 MB/s", Format.Speed(34.2 * 1024 * 1024), "velocidade");
    T.Eq("~1h40", Format.Eta(6000), "horas"); T.Eq("~5 min", Format.Eta(290), "minutos"); T.Eq("~30 s", Format.Eta(30), "segundos");
    T.Eq("1.900", Format.Count(1900), "milhar");
}
```

- [ ] **Step 2:** Rodar `cmd /c build.cmd test`. Esperado: erros de compilação (tipos não existem).
- [ ] **Step 3:** Implementar os tipos acima e o `MemLocation`. `Format.Size`: unidades B, KB, MB, GB, TB em base 1024; uma casa decimal quando o valor é menor que 10, nenhuma caso contrário.
- [ ] **Step 4:** Rodar os testes. Esperado: `ALL PASS`.
- [ ] **Step 5:** Commit `feat(core): tipos, ILocation, caminhos e provedor em memória`.

### Task 3: FsLocation — listar, consultar e operar pastas

**Files:**
- Create: `src\Core\Native.cs`, `src\Core\FsLocation.cs`, `tests\FsTests.cs`

**Interfaces:**
- Consumes: Task 2.
- Produces: `public sealed class FsLocation : ILocation { public static readonly FsLocation Instance; }`. Nesta tarefa: `List`, `Stat`, `CreateDir`, `Rename`, `DeletePermanent`, `FreeSpace`, `SameVolume`, `IsOnline`. Os demais membros lançam `NotImplementedException` até as tarefas 4, 5 e 6.

- [ ] **Step 1: Testes** (integração em `T.TempDir()`):

```csharp
public static void Fs_List_ReturnsItemsInChunks()            // 1.300 arquivos vazios → soma dos blocos == 1.300; nenhum bloco > Tuning.ListChunk
public static void Fs_List_SetsFlags()                        // pasta → Directory; arquivo oculto → Hidden; somente leitura → ReadOnly
public static void Fs_List_JunctionIsDirLink()                // cria junção com `cmd /c mklink /J`; item tem Directory | DirLink
public static void Fs_Stat_Missing_ReturnsNull()
public static void Fs_Stat_File_SizeAndTimes()                // grava 5 bytes, define mtime 2020-01-02 03:04:06 UTC → Size == 5, ModifiedUtc igual
public static void Fs_LongPath_CreateListDelete()             // pasta aninhada até 400 caracteres: CreateDir, List devolve o arquivo, DeletePermanent remove
public static void Fs_NameWithTrailingDotAndUnicode()         // "relatório. " e "日本語.txt": CreateDir/List/Rename funcionam
public static void Fs_Rename_ToExisting_Throws()              // IOException; os dois arquivos continuam intactos
public static void Fs_DeletePermanent_ReadOnlyFile_Deleted()  // Review Focus 4
public static void Fs_DeletePermanent_TreeWithReadOnly_Deleted()
public static void Fs_FreeSpace_Positive_And_SameVolume()     // FreeSpace(temp) > 0; SameVolume(temp\a, temp\b) == true
```

- [ ] **Step 2:** Rodar os testes novos. Esperado: `FAIL` em todos.
- [ ] **Step 3:** Implementar. `List` usa `FindFirstFileExW` com `FindExInfoBasic` e `FIND_FIRST_EX_LARGE_FETCH`, entrega blocos de até `Tuning.ListChunk`, ignora `.` e `..`. `CloudOnly` = atributo `0x00400000` ou `0x1000`. `DirLink` = diretório com `FILE_ATTRIBUTE_REPARSE_POINT` e marca `0xA0000003` ou `0xA000000C`. `DeletePermanent` limpa o atributo somente leitura antes de apagar e não entra em `DirLink` (remove só o link).
- [ ] **Step 4:** Rodar os testes. Esperado: `ALL PASS`.
- [ ] **Step 5:** Commit `feat(core): FsLocation lista, consulta e operações de pasta`.

### Task 4: Leitor, gravador seguro e xxHash64

**Files:**
- Create: `src\Core\FsIo.cs`, `src\Core\XxHash64.cs`, `tests\IoTests.cs`
- Modify: `src\Core\FsLocation.cs` (`OpenRead`, `OpenWrite`)

**Interfaces:**
- Consumes: `Block`, `BlockPool`, `IReader`, `IWriter`, `Tuning`.
- Produces: `FsLocation.OpenRead/OpenWrite`. `public sealed class XxHash64 { public void Append(IntPtr p, int count); public ulong Digest(); public static ulong Of(byte[] data); }`.

- [ ] **Step 1: Testes:**

```csharp
public static void XxHash_KnownVectors() {
    T.Eq(0xEF46DB3751D8E999UL, XxHash64.Of(new byte[0]), "vazio");
    T.Eq(0x44BC2CF5AD770999UL, XxHash64.Of(Encoding.ASCII.GetBytes("abc")), "abc");
}
public static void XxHash_ChunkedEqualsWhole()       // 3 MB aleatórios (semente fixa): Append em pedaços de 1 MB, 7 e 65.521 bytes == Of(inteiro)
public static void Io_RoundTrip_AllSizes()           // tamanhos 0, 1, 4095, 4096, 4097, Tuning.Block, Tuning.LargeFile + 1: gravar, Commit, ler de volta → bytes idênticos e Stat().Size exato
public static void Io_TempInvisibleUntilCommit()     // depois de Write+Close: Stat(final) == null e Stat(TempPath) != null; TempPath termina com Tuning.TempSuffix; depois de Commit: o inverso
public static void Io_Abort_RemovesTemp()
public static void Io_Commit_AppliesTimesAndAttributes()   // source com mtime 2021-05-06 07:08:10 UTC, ctime 2019-01-01, ReadOnly | Hidden → destino igual
public static void Io_Commit_ExistingWithoutReplace_Throws() // IOException; o existente intacto; o temporário continua lá para Abort
public static void Io_Commit_ReplacesReadOnlyExisting()    // Review Focus 4
public static void Io_ZeroByteFile_Created()               // Review Focus 5
public static void Io_LongFinalName_UsesShortTemp()        // nome final de 250 caracteres: grava e confirma sem erro
public static void Io_OpenRead_LockedFile_Throws()         // arquivo aberto com FileShare.None → IOException
public static void Io_OpenRead_NoCache_SmallUnaligned()    // 4.097 bytes lidos com noCache = true → bytes idênticos
public static void Io_FileSymlink_ReadsTargetContent()     // link (cmd /c mklink) para um arquivo de 3 MB: lê os 3 MB mesmo com sizeHint 0; se o mklink falhar por falta de privilégio, imprime SKIP e passa
```

- [ ] **Step 2:** Rodar. Esperado: `FAIL`.
- [ ] **Step 3:** Implementar. Arquivos com `sizeHint >= Tuning.LargeFile`, e toda leitura com `noCache`, abrem com `FILE_FLAG_NO_BUFFERING | FILE_FLAG_SEQUENTIAL_SCAN`; os demais com E/S comum e `FILE_FLAG_SEQUENTIAL_SCAN`. O leitor lê até o fim real do arquivo; `sizeHint` só escolhe o modo de abertura. No gravador sem cache, o último bloco não alinhado é gravado arredondado para cima até o setor e o arquivo é truncado no tamanho exato em `Close`. O nome temporário é `finalPath + Tuning.TempSuffix`; se o nome passar de 255 caracteres, é `~pg` + 8 dígitos hexadecimais + `.tmp` na mesma pasta. `Commit` com `replaceExisting` usa `MoveFileExW` com `MOVEFILE_REPLACE_EXISTING` depois de limpar o somente leitura do existente. xxHash64 com semente 0, em código `unsafe`.
- [ ] **Step 4:** Rodar. Esperado: `ALL PASS`.
- [ ] **Step 5:** Commit `feat(core): leitor, gravador com temporário e xxHash64`.

### Task 5: Discos e velocidade USB

**Files:**
- Create: `src\Core\Disks.cs`, `src\Core\UsbSpeed.cs`, `tests\DiskTests.cs`
- Modify: `src\Core\FsLocation.cs` (`DeviceKey`, `KindOf`)

**Interfaces:**
- Produces:

```csharp
public sealed class DiskInfo { public int Number; public bool SeekPenalty; public int BusType; public bool Removable; }
public static class Disks {
    public static DiskInfo ForPath(string path);                      // null para rede ou falha
    public static DeviceKind Classify(DiskInfo d, bool isNetwork);    // função pura
    public static string Key(string path);                            // "disk:<n>", "net:\\servidor" ou "unknown:<raiz>"
}
public sealed class UsbLink { public bool IsUsb; public int SpeedCode; public bool PortHasUsb3; public string Label; }
public static class UsbSpeed {
    public static string LabelFor(int speedCode, bool superSpeedPlus);   // pura
    public static UsbLink ForDrive(string root);                         // IsUsb == false quando não é USB ou não deu para ler
}
```

- [ ] **Step 1: Testes:**

```csharp
public static void Disks_Classify() {
    T.Eq(DeviceKind.Shared,    Disks.Classify(new DiskInfo { SeekPenalty = false, BusType = 17 }, false), "NVMe");
    T.Eq(DeviceKind.Shared,    Disks.Classify(new DiskInfo { SeekPenalty = false, BusType = 11 }, false), "SSD SATA");
    T.Eq(DeviceKind.Exclusive, Disks.Classify(new DiskInfo { SeekPenalty = true,  BusType = 11 }, false), "HD mecânico");
    T.Eq(DeviceKind.Exclusive, Disks.Classify(new DiskInfo { SeekPenalty = false, BusType = 7  }, false), "USB");
    T.Eq(DeviceKind.Exclusive, Disks.Classify(new DiskInfo { Removable = true,    BusType = 12 }, false), "cartão SD");
    T.Eq(DeviceKind.Exclusive, Disks.Classify(null, true), "rede");
    T.Eq(DeviceKind.Exclusive, Disks.Classify(null, false), "desconhecido é tratado como exclusivo");
}
public static void Disks_Key_SameDiskSameKey()   // Key(temp\a) == Key(temp\b) e começa com "disk:"
public static void Disks_Key_Unc()               // T.Eq(@"net:\\srv", Disks.Key(@"\\srv\share\x"), ...)
public static void Disks_SystemDrive_IsShared()  // nesta máquina C: é NVMe: FsLocation.Instance.KindOf(@"C:\") == Shared
public static void Usb_LabelFor() {
    T.Eq("USB 1 · 12 Mb/s", UsbSpeed.LabelFor(1, false), "full");
    T.Eq("USB 2 · 480 Mb/s", UsbSpeed.LabelFor(2, false), "high");
    T.Eq("USB 3 · 5 Gb/s", UsbSpeed.LabelFor(3, false), "super");
    T.Eq("USB 3 · 10 Gb/s", UsbSpeed.LabelFor(3, true), "super plus");
}
public static void Usb_ForDrive_InternalDisk_NotUsb()   // UsbSpeed.ForDrive(@"C:\").IsUsb == false
```

- [ ] **Step 2:** Rodar. Esperado: `FAIL`.
- [ ] **Step 3:** Implementar `Disks` com `IOCTL_STORAGE_GET_DEVICE_NUMBER` e `IOCTL_STORAGE_QUERY_PROPERTY` (`StorageDeviceSeekPenaltyProperty` e `StorageDeviceProperty` para barramento e removível).
- [ ] **Step 4:** Implementar `UsbSpeed.ForDrive` com este caminho: número do disco da unidade → instância do disco via `SetupDiGetClassDevs(GUID_DEVINTERFACE_DISK)` casando o número → `CM_Get_Parent` até a instância `USB\VID_...` → porta via `CM_Get_DevNode_Registry_Property(CM_DRP_ADDRESS)` → hub pai via `CM_Get_Parent` → abrir `\\?\<instância do hub com # no lugar de \>#{f18a0e88-c30c-11d0-8815-00a0c906bed8}` → os `IOCTL` e deslocamentos do Apêndice A do design (`docs\referencia\usb-portas.ps1` é a referência que funcionou). O mesmo caminho serve para um hub externo; sem hub para testar, anotar como não validado.
- [ ] **Step 5:** Rodar. Esperado: `ALL PASS`.
- [ ] **Step 6:** Verificação manual, se houver pendrive conectado: `bin\PathGridTests.exe Usb_RemovableDrives_ReadWithoutError` (teste que, para cada unidade removível, chama `ForDrive`, imprime o resultado e exige que não lance e que `Label` não seja vazio quando `IsUsb`; sem unidade removível, passa). Anotar o resultado em `docs\TESTES-FASE1.md`. Sem pendrive, anotar "não verificado em aparelho real".
- [ ] **Step 7:** Commit `feat(core): classificação de discos e velocidade USB`.

### Task 6: Lixeira — enviar e restaurar

**Files:**
- Create: `src\Core\RecycleBin.cs`, `tests\RecycleTests.cs`
- Modify: `src\Core\FsLocation.cs` (`CanRecycle`, `Recycle`, `Restore`)

**Interfaces:**
- Produces: `public static class RecycleBin { public static bool Supported(string path); public static IList<string> Send(IList<string> paths); public static void Restore(string token, string originalPath); }`. `Send` devolve um resultado por caminho, na mesma ordem: o token; `null` se o item foi apagado sem ir para a Lixeira (o usuário aceitou o aviso do próprio Windows); ou `RecycleBin.NotDeleted` (`""`) se o item continua no disco. O token é o caminho do arquivo `$R...` dentro de `<unidade>:\$Recycle.Bin\<SID>\`.

Esta tarefa também resolve o risco registrado no design (seção 12): se os testes abaixo não passarem de forma confiável, **parar e relatar**, porque o design prevê trocar a Lixeira por uma pasta de desfazer própria e isso é decisão do Leandro.

- [ ] **Step 1: Testes** (em `T.TempDir()`, que fica em C:):

```csharp
public static void Recycle_SendThenRestore_File()     // grava "abc"; token = Send; arquivo some e File.Exists(token); Restore → conteúdo "abc" de volta e token não existe mais
public static void Recycle_SendThenRestore_Folder()   // pasta com 2 arquivos e 1 subpasta volta inteira
public static void Recycle_Restore_OriginalOccupied_Throws()  // recria o original antes de restaurar → IOException; o item continua na Lixeira
public static void Recycle_Supported_LongPath_False() // caminho com mais de 259 caracteres → false
public static void Recycle_TwoFilesSameName_DistinctTokens()
public static void Recycle_Batch_100Files_TokensInOrder()     // Send de 100 arquivos numa chamada: 100 tokens distintos; cada Restore devolve o conteúdo do arquivo certo
```

- [ ] **Step 2:** Rodar. Esperado: `FAIL`.
- [ ] **Step 3:** Implementar. `Send`: uma chamada de `SHFileOperationW` para a lista inteira, com `FO_DELETE` e `FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI | FOF_WANTNUKEWARNING` (o último faz o próprio Windows perguntar quando um item é grande demais para a Lixeira, em vez de apagar de vez em silêncio); em seguida varre os arquivos `$I*` do SID do usuário criados desde o início da chamada, lê o caminho original de cada um (cabeçalho de versão de 8 bytes, tamanho de 8, data de 8; na versão 2 seguem 4 bytes com o comprimento e o caminho em UTF-16) e devolve o `$R` correspondente a cada caminho. Um caminho que sumiu sem deixar `$I` recebe token `null`. `Restore`: move o `$R` para o caminho original e apaga o `$I`. `Supported`: unidade fixa com pasta `$Recycle.Bin` e caminho de até 259 caracteres.
- [ ] **Step 4:** Rodar 5 vezes seguidas. Esperado: `ALL PASS` nas 5. Cada teste apaga da Lixeira (os arquivos `$R` e `$I` do token) o que não restaurou, para não deixar lixo na Lixeira do Leandro.
- [ ] **Step 5:** Commit `feat(core): enviar para a Lixeira e restaurar`.

---

## Bloco B — Motor de cópia

### Task 7: Regras de conflito

**Files:**
- Create: `src\Core\ConflictRules.cs`, `tests\RulesTests.cs`

**Interfaces:**
- Produces:

```csharp
public enum JobKind { Copy, Move, Delete }
public enum ConflictPolicy { AskAtEnd, Skip, Replace, KeepBoth }
public enum ConflictChoice { Replace, Skip, KeepBoth, ReplaceIfNewer }
public enum Decision { Copy, SkipIdentical, Conflict, Skip, Replace, KeepBoth }
public static class ConflictRules {
    public static bool Identical(Item source, Item existing);
    public static Decision Decide(Item source, Item existing, JobKind kind, ConflictPolicy policy);   // existing == null → Copy
    public static Decision Apply(ConflictChoice choice, Item source, Item existing);
}
```

- [ ] **Step 1: Testes:**

```csharp
public static void Rules_Identical_SameSizeWithin2s()   // mesma size, mtime +2 s → true; +3 s → false; size diferente → false
public static void Rules_NoExisting_Copies()
public static void Rules_AskAtEnd_Copy_IdenticalSkipped_DifferentConflict()
public static void Rules_AskAtEnd_Move_IdenticalIsConflict()   // mover nunca pula por suposição
public static void Rules_Policies() {   // existente diferente
    T.Eq(Decision.Skip,     ConflictRules.Decide(src, other, JobKind.Copy, ConflictPolicy.Skip), "pular");
    T.Eq(Decision.Replace,  ConflictRules.Decide(src, other, JobKind.Copy, ConflictPolicy.Replace), "substituir");
    T.Eq(Decision.KeepBoth, ConflictRules.Decide(src, other, JobKind.Copy, ConflictPolicy.KeepBoth), "manter os dois");
}
public static void Rules_Policy_Replace_IdenticalStillSkipped_OnCopy()
public static void Rules_Apply_ReplaceIfNewer()   // origem mais nova → Replace; mais velha ou igual → Skip
public static void Rules_FileVersusFolder_IsConflict()  // origem arquivo, existente pasta (ou o inverso) → Conflict em qualquer política
```

- [ ] **Step 2:** Rodar. Esperado: `FAIL`.
- [ ] **Step 3:** Implementar. `Identical` exige os dois serem arquivos, tamanhos iguais e diferença de `ModifiedUtc` de até `Tuning.IdenticalToleranceSeconds`.
- [ ] **Step 4:** Rodar. Esperado: `ALL PASS`.
- [ ] **Step 5:** Commit `feat(core): regras de conflito`.

### Task 8: Diário e cópia de um arquivo

**Files:**
- Create: `src\Core\Journal.cs`, `src\Core\Transfer.cs`, `tests\TransferTests.cs`

**Interfaces:**
- Consumes: `ILocation`, `Block`, `BlockPool`, `XxHash64`, `Tuning`.
- Produces:

```csharp
public enum JournalKind { Created, CreatedDir, Replaced, Moved, Renamed, Recycled }
public sealed class JournalEntry { public JournalKind Kind; public string Path, From, RecycleToken; public long Size; public DateTime ModifiedUtc; }
public sealed class Journal {
    public Journal(string title, ILocation location);   // location: onde ficam os caminhos das entradas
    public string Title { get; }  public ILocation Location { get; }
    // Title: "copiar 3 itens", "mover 1 item", "excluir 3 itens", "renomear <nome>", "nova pasta <nome>" (N = itens de topo)
    public IList<JournalEntry> Entries { get; }  public int Count { get; }
    public void Add(JournalEntry e);  public void Clear();   // itens pulados não entram no diário: são só contados em JobProgress
}  // Add é seguro entre threads

public sealed class PauseGate { public void Pause(); public void Resume(); public bool IsPaused { get; } public void Wait(CancellationToken ct); }
public sealed class VerifyException : IOException { }
public static class Transfer {
    // Copia um arquivo e registra no diário (Created ou Replaced). Devolve os bytes copiados.
    public static long CopyFile(ILocation src, Item item, ILocation dst, string destPath, bool replaceExisting, bool verify, bool durable,
                                PauseGate gate, CancellationToken ct, Action<int> onBytes, Journal journal);
}
```

- [ ] **Step 1: Testes** (com `MemLocation`, mais um caso em disco real):

```csharp
public static void Transfer_Copy_BytesEqual_JournalCreated()      // 5 MB: destino idêntico; 1 entrada Created com Path, Size e ModifiedUtc do destino
public static void Transfer_Copy_PreservesTimes()
public static void Transfer_Replace_WithRecycle_JournalHasToken() // destino existente; RecycleSupported = true → entrada Replaced com RecycleToken != null; o antigo está na Lixeira falsa
public static void Transfer_Replace_NoRecycle_TokenNull()
public static void Transfer_Verify_Corruption_ThrowsAndCleans()   // CorruptWrite: VerifyException; Stat(dest) == null; nenhum temporário; diário vazio
public static void Transfer_Verify_Ok_Commits()
public static void Transfer_Cancel_RemovesTemp()                  // cancela no 2º bloco: OperationCanceledException; sem destino nem temporário
public static void Transfer_Pause_Holds_ThenResumes()             // pausa depois do 1º bloco; 300 ms depois onBytes não avançou; Resume conclui
public static void Transfer_ReadError_PropagatesAndCleans()       // FailRead: IOException; sem temporário
public static void Transfer_OnBytes_SumsToSize()
public static void Transfer_RealDisk_LargeFile()                  // Tuning.LargeFile + 12.345 bytes entre duas pastas temporárias, verify = true
```

- [ ] **Step 2:** Rodar. Esperado: `FAIL`.
- [ ] **Step 3:** Implementar. Uma thread lê blocos do `BlockPool` e os põe numa fila limitada a `Tuning.PipelineBlocks`; a thread chamadora grava. O gravador é fechado com `Close(verify || durable)`: sem conferência e sem `durable` não há descarga por arquivo (a meta M4 depende disso). Com `verify`, o hash é calculado sobre os blocos lidos; depois do `Close`, o temporário é relido por `dst.OpenRead(writer.TempPath, size, true)` e comparado. Ao substituir com `dst.CanRecycle(destPath)`, o existente vai para a Lixeira (`dst.Recycle`) antes do `Commit`, e o token entra na entrada `Replaced`. Se o resultado for `""` (o existente não saiu do lugar), a cópia desse arquivo falha com `IOException` e o temporário é apagado. Em qualquer falha ou cancelamento: `Abort`, blocos devolvidos ao pool.
- [ ] **Step 4:** Rodar. Esperado: `ALL PASS`.
- [ ] **Step 5:** Commit `feat(core): diário e cópia de arquivo com conferência, pausa e cancelamento`.

### Task 9: Trabalho de cópia

**Files:**
- Create: `src\Core\Job.cs`, `src\Core\Scanner.cs`, `tests\JobTests.cs`

**Interfaces:**
- Consumes: Tasks 2, 7, 8.
- Produces:

```csharp
public enum JobState { Queued, Running, Paused, WaitingDevice, Finished, Cancelled }
public sealed class JobSpec { public JobKind Kind; public ILocation Source, Dest; public List<string> SourcePaths; public string DestDir;
                              public ConflictPolicy Policy; public bool Verify; public bool Permanent;
                              public List<KeyValuePair<string, string>> Pairs; }   // Pairs: origem → destino exatos (Tarefa 10); null no uso normal
public sealed class Conflict  { public Item Source, Existing; public string DestPath; }
public sealed class ItemError { public Item Source; public string DestPath, Message; public bool AccessDenied; }
public sealed class JobProgress { public JobState State; public bool Counting; public long FilesDone, FilesTotal, BytesDone, BytesTotal;
                                  public double SpeedNow, SpeedAvg, EtaSeconds; public string CurrentName, Warning;
                                  public int Identical, Conflicts, Errors, SkippedLinks;
                                  public long Copied; public double ElapsedSeconds; }   // Copied: arquivos de fato transferidos (ou movidos, ou excluídos); ElapsedSeconds: tempo rodando, sem contar pausas
public sealed class Job {
    public Job(JobSpec spec);
    public JobSpec Spec { get; }  public Journal Journal { get; }
    public IList<Conflict> PendingConflicts { get; }  public IList<ItemError> PendingErrors { get; }
    public JobProgress Snapshot();
    public void Run();                 // bloqueia até não haver mais trabalho; pode ser chamado de novo depois de Resolve ou RetryErrors
    public void Pause(); public void Resume(); public void Cancel();
    public event Action StateChanged;  // depois de cada mudança de State; a fila (Tarefa 11) escuta
    public string Title { get; }       // "<1º item>[ +N] → <dois últimos trechos do destino>", ex.: "202601_a +2 → Fotos\iPhone16"; em Delete, só a parte da esquerda
}
```

`EtaSeconds` é `-1` enquanto `Counting` for verdadeiro ou a velocidade for zero. `SpeedNow` é a média dos últimos 3 segundos.

- [ ] **Step 1: Testes** (com `MemLocation`):

```csharp
public static void Job_Copy_Tree_AllFilesAndDirs()                 // árvore de 3 níveis com 40 arquivos: destino igual; FilesDone == FilesTotal == 40; State == Finished
public static void Job_Copy_StartsBeforeCountFinishes()            // origem com List lento (gancho): o primeiro arquivo chega ao destino enquanto Snapshot().Counting ainda é true
public static void Job_Copy_Rerun_AllIdentical_NothingWritten()    // repetir a mesma cópia: Identical == 40; contador de gravações do destino não muda; diário vazio
public static void Job_Copy_AskAtEnd_DifferentBecomesConflict()    // 1 arquivo diferente no destino: os outros 39 copiam; PendingConflicts.Count == 1; o existente intacto
public static void Job_Copy_PolicyKeepBoth_NamesWithCounter()      // "a.txt" existente diferente → cria "a (2).txt"
public static void Job_Copy_ErrorOnOneFile_ContinuesOthers()       // FailRead em 1: PendingErrors.Count == 1 com Message não vazia; os outros copiados
public static void Job_Copy_DirLink_Skipped()                      // SkippedLinks == 1; nada dentro do link é copiado
public static void Job_Copy_EmptyDirAndZeroByteFile_Created()      // Review Focus 5
public static void Job_Copy_IntoSameFolder_KeepsBoth()             // Review Focus 1: DestDir == pasta da origem → "nome (2)"
public static void Job_Copy_IntoOwnSubfolder_IsErrorNoRecursion()  // Review Focus 1: PendingErrors.Count == 1, Message "O destino fica dentro da origem."; termina em menos de 2 s
public static void Job_Copy_DiskFullDuringWrite_PausesOnce()            // Review Focus 2: FreeSpaceUnknown e Capacity estoura no 5º arquivo: State == Paused; Warning "Disco de destino cheio."; PendingErrors.Count == 1; sem temporário
public static void Job_Copy_FileLargerThanFree_IsItemError()       // 1 arquivo de 10 MB com 5 MB livres e 5 pequenos: erro só no grande, Message "Não cabe no espaço livre do destino."; os pequenos copiados
public static void Job_Copy_NotEnoughSpace_AfterCount_Pauses()     // FreeSpace menor que o total: ao fim da contagem State == Paused; Warning "Não há espaço suficiente no destino."
public static void Job_Copy_DeviceGoesOffline_WaitsThenResumes()   // Offline = true no meio: WaitingDevice; ao voltar, termina com tudo copiado
public static void Job_Copy_Cancel_KeepsFinishedRemovesTemp()
public static void Job_Copy_Journal_ListsCreatedDirsAndFiles()     // CreatedDir só para pastas que não existiam
public static void Job_Copy_SmallFilesShared_RunInParallel()       // origem e destino Shared, 200 arquivos de 10 KB, gravação com atraso de 5 ms: pico de gravações simultâneas > 1 e <= Tuning.SmallParallel
public static void Job_Copy_SmallFilesExclusive_OneAtATime()       // destino Exclusive: pico == 1
public static void Job_Snapshot_TotalsGrowWhileCounting_ThenExact()
public static void Job_Title_And_JournalTitle()                    // origens X:\DCIM\202601_a e mais 2, destino C:\OneDrive\Fotos\iPhone16 → Title "202601_a +2 → Fotos\iPhone16" e Journal.Title "copiar 3 itens"; com 1 origem, "copiar 1 item"
public static void Job_RealDisk_Tree_WithVerify()                  // FsLocation, 300 arquivos de tamanhos variados incluindo um maior que Tuning.LargeFile
```

- [ ] **Step 2:** Rodar. Esperado: `FAIL`.
- [ ] **Step 3:** Implementar `Scanner`: percorre `SourcePaths` numa thread, entrega itens numa fila, soma `FilesTotal` e `BytesTotal`, não entra em `DirLink`.
- [ ] **Step 4:** Implementar `Job.Run` para `JobKind.Copy`, com as regras: destino de cada item = `PathUtil.Combine(DestDir, caminho relativo)`; decisão por `ConflictRules.Decide` com `Dest.Stat`; paralelismo de `Tuning.SmallParallel` só quando origem e destino são `Shared` e o arquivo é menor que `Tuning.SmallFile`; um item de topo cujo destino é o próprio caminho de origem recebe `PathUtil.KeepBothName`; um arquivo maior que `Dest.FreeSpace` (quando conhecido) vira erro daquele item e a cópia segue; erro de disco cheio durante a gravação (`HResult` 0x80070070 ou 0x80070027) pausa o trabalho uma vez; uma falha de E/S com `IsOnline` falso na origem ou no destino põe o trabalho em `WaitingDevice`, que consulta `IsOnline` a cada 2 s e retoma do item que falhou; ao fim da contagem compara `Dest.FreeSpace` com o que falta.
- [ ] **Step 5:** Rodar. Esperado: `ALL PASS`.
- [ ] **Step 6:** Commit `feat(core): trabalho de cópia com início imediato, iguais, conflitos e erros`.

### Task 10: Mover, excluir e operações instantâneas

**Files:**
- Create: `src\Core\InstantOps.cs`
- Modify: `src\Core\Job.cs`, `tests\JobTests.cs`

**Interfaces:**
- Produces: `Job.Run` para `JobKind.Move`, `JobKind.Delete` e para `JobSpec.Pairs`.

```csharp
public static class InstantOps {
    public static Journal Rename(ILocation loc, string path, string newName);          // entrada Renamed; IOException se o nome existe
    public static Journal NewFolder(ILocation loc, string dir, string name);           // entrada CreatedDir; se existe, usa KeepBothName
    public static bool IsInstant(JobSpec spec);   // Move com todas as origens no mesmo volume do destino, ou Delete não permanente com até Tuning.InstantDeleteMax origens
}
```

- [ ] **Step 1: Testes:**

```csharp
public static void Move_SameVolume_RenamesNoCopy()            // contador de gravações == 0; entradas Moved com From e Path
public static void Move_SameVolume_ExistingDifferent_Conflict()
public static void Move_SameVolume_ExistingFolder_MergesChildren()  // destino já tem a pasta "a" com outros arquivos: os filhos são movidos para dentro dela; a pasta de origem some; os arquivos que já estavam lá continuam
public static void Move_SameVolume_IntoSameFolder_NoOp()      // nada muda; diário vazio
public static void Move_CrossVolume_CopiesThenDeletesSource() // origem some; destino completo; entradas Moved
public static void Move_CrossVolume_VerifyFails_SourceKept()  // CorruptWrite + Verify: origem intacta; PendingErrors.Count == 1
public static void Move_CrossVolume_ErrorOnOne_ThatSourceKept_OthersMoved()
public static void Move_CrossVolume_RemovesEmptiedSourceDirs_KeepsNonEmpty()
public static void Move_CrossVolume_ReadOnlySource_Deleted()  // Review Focus 4
public static void Move_IdenticalExisting_IsConflict_SourceKept()
public static void Delete_Recycle_JournalHasTokens()          // entradas Recycled, uma por item de topo
public static void Delete_Permanent_NoJournal()
public static void Delete_NoRecycleSupport_NotPermanent_IsError()  // PendingErrors com Message "Este local não tem Lixeira."
public static void Instant_Rename_Journal_And_ExistingThrows()
public static void Instant_NewFolder_ExistingGetsCounter()    // "Nova pasta" existe → "Nova pasta (2)"
public static void Instant_IsInstant_Rules()
public static void Job_Pairs_TransfersExactPaths()            // Pairs com 2 arquivos para pastas diferentes: cada um chega ao caminho exato; pastas-pai criadas; SourcePaths e DestDir ignorados
```

- [ ] **Step 2:** Rodar. Esperado: `FAIL`.
- [ ] **Step 3:** Implementar. Mover entre volumes copia com `durable = true` (o destino está no disco antes de a origem sumir) e apaga a origem de cada arquivo logo depois do `Commit` (e da conferência, se ligada) daquele arquivo. Mover no mesmo volume renomeia os itens de topo; se o destino já tem uma pasta com o mesmo nome, desce um nível e aplica a mesma regra aos filhos, removendo a pasta de origem se ficar vazia. É o mesmo volume só quando `ReferenceEquals(Source, Dest)` e `Source.SameVolume`. Excluir para a Lixeira chama `Recycle` em lotes de `Tuning.RecycleBatch`; um resultado `""` vira erro do item (`Não foi possível enviar para a Lixeira.`) e um resultado `null` não gera entrada no diário. Com `Pairs` preenchido, o trabalho não percorre pastas: transfere cada par para o caminho exato.
- [ ] **Step 4:** Rodar. Esperado: `ALL PASS`.
- [ ] **Step 5:** Commit `feat(core): mover seguro, excluir e operações instantâneas`.

### Task 11: Fila

**Files:**
- Create: `src\Core\CopyQueue.cs`, `tests\QueueTests.cs`

**Interfaces:**
- Consumes: `Job`, `JobSpec`, `InstantOps.IsInstant`, `ILocation.DeviceKey/KindOf`.
- Produces:

```csharp
public sealed class CopyQueue {
    public static readonly CopyQueue Instance;
    public CopyQueue();                    // instâncias próprias nos testes
    public Job Enqueue(JobSpec spec);
    public IList<Job> Jobs { get; }        // cópia da lista, na ordem
    public void MoveUp(Job j); public void MoveDown(Job j);
    public void StartNow(Job j);           // ignora a regra de dispositivos
    public void Requeue(Job j);            // depois de Resolve ou RetryErrors
    public void Dismiss(Job j);            // só Finished ou Cancelled
    public bool HasActive { get; }         // há trabalho Queued, Running, Paused ou WaitingDevice
    public string BlockedOn(Job j);        // raiz do caminho cujo dispositivo está ocupado (ex.: "F:\"), ou null
    public bool WaitIdle(int ms);          // true quando não resta trabalho Queued nem Running
    public event Action Changed;           // disparado numa thread de trabalho
}
```

Regra: a cada mudança, percorre a fila na ordem e inicia todo trabalho cujos dispositivos `Exclusive` estão livres e cujos dispositivos `Shared` têm menos de `Tuning.SharedLimit` trabalhos. Trabalhos instantâneos iniciam sempre, na hora.

- [ ] **Step 1: Testes** (`MemLocation` com raízes de tipos diferentes e gravação com atraso):

```csharp
public static void Queue_TwoJobsSameExclusive_RunOneAfterAnother()   // nunca os dois Running ao mesmo tempo
public static void Queue_TwoJobsShared_RunTogether()
public static void Queue_SharedLimit_Respected()                     // 5 trabalhos no mesmo Shared: pico de Running == Tuning.SharedLimit
public static void Queue_LaterJobWithFreeDevices_StartsWhileEarlierWaits()
public static void Queue_PhoneToSsd_DoesNotBlock_SsdToSsd()          // caso do design: A (Exclusive X → Shared C) rodando; B (Shared D → Shared C) começa na hora
public static void Queue_MoveUp_ChangesStartOrder()
public static void Queue_StartNow_IgnoresRule()
public static void Queue_Instant_BypassesBusyDevice()                // mover no mesmo volume conclui com um trabalho longo ocupando o disco
public static void Queue_Paused_KeepsDevice()                        // trabalho pausado continua segurando o dispositivo exclusivo
public static void Queue_Cancelled_ReleasesDevice()
// o teste de Requeue fica na Tarefa 12, onde Job.Resolve passa a existir
public static void Queue_Changed_FiresOnStateChanges()
public static void Queue_BlockedOn_ReturnsBusyRoot()                 // segundo trabalho no mesmo Exclusive X: BlockedOn == @"X:\"; depois que o primeiro termina, null
```

- [ ] **Step 2:** Rodar. Esperado: `FAIL`.
- [ ] **Step 3:** Implementar. Cada trabalho roda em uma thread própria que chama `Job.Run`.
- [ ] **Step 4:** Rodar 3 vezes. Esperado: `ALL PASS` nas 3 (testes de concorrência não podem ser instáveis).
- [ ] **Step 5:** Commit `feat(core): fila com dispositivos exclusivos e compartilhados`.

### Task 12: Resolver conflitos e repetir erros

**Files:**
- Modify: `src\Core\Job.cs`, `tests\JobTests.cs`

**Interfaces:**
- Produces: `public void Resolve(IList<Conflict> items, ConflictChoice choice);`, `public void RetryErrors();` e `public void DismissErrors();` em `Job`. Os dois primeiros tiram os itens das listas pendentes e os recolocam como trabalho; `DismissErrors` só esvazia `PendingErrors`; quem chama em seguida é `Job.Run` (testes) ou `CopyQueue.Requeue` (programa). Esta tarefa também modifica `tests\QueueTests.cs`, com o teste de `Requeue`.

- [ ] **Step 1: Testes:**

```csharp
public static void Resolve_Replace_OverwritesAndJournalsReplaced()
public static void Resolve_Skip_LeavesExisting_NoJournal()
public static void Resolve_KeepBoth_CreatesCounterName()
public static void Resolve_ReplaceIfNewer_OnlyNewerReplaced()       // 2 conflitos, um com origem mais nova: 1 substituído, 1 intacto
public static void Resolve_Subset_OthersStayPending()
public static void Resolve_Move_Replace_ThenSourceDeleted()
public static void Resolve_ExistingBecameFolder_Replace_IsError()   // o existente virou pasta depois do conflito: Message "Já existe uma pasta com o nome deste arquivo."
public static void RetryErrors_AfterCauseFixed_Copies()             // FailRead removido: PendingErrors fica vazio e o arquivo chega
public static void RetryErrors_StillFailing_StaysInErrors()
public static void DismissErrors_EmptiesList_NothingCopied()
public static void Queue_Requeue_AfterResolve_RunsAgain()           // em tests\QueueTests.cs: trabalho com 1 conflito termina; Resolve(Replace) e queue.Requeue → roda de novo e o arquivo é substituído
```

- [ ] **Step 2:** Rodar. Esperado: `FAIL`.
- [ ] **Step 3:** Implementar.
- [ ] **Step 4:** Rodar. Esperado: `ALL PASS`.
- [ ] **Step 5:** Commit `feat(core): resolver conflitos no fim e repetir erros`.

### Task 13: Desfazer

**Files:**
- Create: `src\Core\UndoStack.cs`, `tests\UndoTests.cs`

**Interfaces:**
- Consumes: `Journal` (com `Location`), `ILocation`, `CopyQueue`, `JobSpec.Pairs`.
- Produces:

```csharp
public sealed class UndoResult { public int Undone; public IList<string> SkippedChanged; public Job FollowUp; public bool NeedsPermanentConfirm; public string Message; }
public sealed class UndoStack {
    public static readonly UndoStack Instance;
    public UndoStack();
    public void Push(Journal j);          // ignora diário vazio; mantém os últimos Tuning.UndoMax
    public Journal Peek();                // null se vazio
    public int Count { get; }
    public UndoResult UndoLast(CopyQueue queue, bool allowPermanentDelete);   // usa Journal.Location
}
```

`Message` é o texto da barra de estado: `"Desfeito: " + Title` quando tudo foi desfeito; `"Desfeito em parte: N itens foram alterados depois e ficaram como estão."` quando `SkippedChanged` não está vazio; `"Nada para desfazer."` com a pilha vazia.

- [ ] **Step 1: Testes** (`MemLocation`):

```csharp
public static void Undo_Rename_RestoresName()
public static void Undo_NewFolder_RemovesEmpty_RecyclesIfHasContent()
public static void Undo_Copy_RecyclesOnlyCreated()              // arquivos pulados como iguais continuam; os criados vão para a Lixeira falsa; pastas criadas e agora vazias somem
public static void Undo_Copy_NoRecycle_NeedsConfirm_ThenDeletes() // allowPermanentDelete = false → NeedsPermanentConfirm e nada apagado; true → apagados
public static void Undo_Replace_RestoresOld()                   // o novo sai, o antigo volta com o conteúdo original
public static void Undo_Replace_NoToken_RemovesNewOnly()
public static void Undo_MoveSameVolume_MovesBack()
public static void Undo_MoveCrossVolume_ReturnsFollowUpJob()    // FollowUp != null; depois de queue.WaitIdle os arquivos movidos estão na origem; um arquivo que já existia na pasta de destino continua lá
public static void Undo_Delete_RestoresFromRecycle()
public static void Undo_ChangedItem_SkippedAndListed()          // 1 arquivo criado foi alterado depois: fica; SkippedChanged.Count == 1; os outros desfeitos
public static void Undo_PartialJob_UndoesOnlyCompleted()        // trabalho cancelado no meio: só o que entrou no diário é desfeito
public static void Undo_Stack_KeepsLast20_PopsInOrder()
public static void Undo_Message_UsesJournalTitle()              // T.Eq("Desfeito: mover 3 itens", r.Message, ...)
public static void Undo_Empty_Message()                         // T.Eq("Nada para desfazer.", r.Message, ...)
public static void Undo_PushEmptyJournal_Ignored()
```

- [ ] **Step 2:** Rodar. Esperado: `FAIL`.
- [ ] **Step 3:** Implementar. As entradas são desfeitas na ordem inversa. Ao desfazer uma substituição, o arquivo novo vai para a Lixeira (onde não há Lixeira, é apagado só com `allowPermanentDelete`) e o antigo é restaurado pelo token. Um item só é desfeito se `Stat` mostrar o mesmo tamanho e a mesma data registrados na entrada. O diário sai da pilha e é esvaziado (`Clear`) quando o desfazer termina. Desfazer um mover entre volumes monta um `JobSpec` de mover com `Pairs` (caminho atual → caminho de origem), só com as entradas que passaram na conferência. Envios para a Lixeira usam uma chamada de `Recycle` com a lista inteira.
- [ ] **Step 4:** Rodar. Esperado: `ALL PASS`.
- [ ] **Step 5:** Commit `feat(core): desfazer a última operação`.

### Task 14: Configurações, registro de atividades e modelo da lista

**Files:**
- Create: `src\Core\Settings.cs`, `src\Core\Log.cs`, `src\Core\ListModel.cs`, `src\Core\Roots.cs`, `tests\SettingsTests.cs`, `tests\ModelTests.cs`

**Interfaces:**
- Produces:

```csharp
public static class Settings {
    public static string Dir;                       // padrão %AppData%\PathGrid; os testes trocam
    public static string Get(string key, string def); public static void Set(string key, string value);
    public static IList<string> GetList(string key); public static void SetList(string key, IList<string> v);
}   // chaves: theme, window, splitter, left, right, favorites, showHidden, verifyDefault, conflictDefault
public static class Log { public static void JobDone(Job j); public static void Info(string area, string msg); public static void Error(string area, Exception ex); }
   // %AppData%\PathGrid\logs\pathgrid.log; ao passar de 2 MB vira .old

public enum SortKey { Name, Size, Modified, Type }
public sealed class ListModel {
    public SortKey Key; public bool Ascending; public string Filter; public bool ShowHidden;
    public void SetItems(IList<Item> items); public void Add(IList<Item> chunk); public void Apply();
    public int Count { get; } public Item this[int index] { get; }
    public int IndexOf(string name);     // -1 se não está na visão
    public int Total { get; }            // antes do filtro
}
public enum RootKind { Fixed, Removable, Network, UserFolder, Favorite }
public sealed class RootEntry { public string Path, Label; public RootKind Kind; public long Total, Free; }
public static class Roots { public static IList<RootEntry> List(); }
```

- [ ] **Step 1: Testes:**

```csharp
public static void Settings_RoundTrip_AndDefault()          // Dir temporário: Set/Get; chave ausente devolve o padrão; sobrevive a recarregar do disco
public static void Settings_CorruptFile_FallsBackToDefaults() // settings.json com lixo: Get devolve o padrão e não lança
public static void Settings_List_RoundTrip()
public static void Model_DirsFirst_NaturalOrder()           // "b", "a10.txt", "a2.txt", pasta "z" → z, a2.txt, a10.txt, b
public static void Model_SortBySize_Descending_DirsStillFirst()
public static void Model_SortByType_ThenName()
public static void Model_Filter_ContainsIgnoreCase_AndAccents() // filtro "foto" casa "Fotos 2024" e "minhaFOTO.jpg"; não casa "video.mp4"; filtro "relatorio" casa "Relatório.docx"
public static void Model_Hidden_ExcludedUnlessShowHidden()  // itens Hidden ou System
public static void Model_Add_ChunksKeepOrder()
public static void Model_IndexOf_AfterFilter()
public static void Model_100k_Apply_Under300ms()            // 100.000 itens: Apply() em menos de 300 ms (parte da meta M5)
public static void Roots_ContainsSystemDrive_WithSpace()    // há uma entrada Fixed com Path "C:\" e Free > 0
```

- [ ] **Step 2:** Rodar. Esperado: `FAIL`.
- [ ] **Step 3:** Implementar. `Settings` usa `JavaScriptSerializer` e grava em arquivo temporário seguido de troca. A ordem por nome usa `StrCmpLogicalW`. `Roots.List` devolve, nesta ordem: Área de Trabalho, Downloads, Documentos, Imagens, favoritos de `Settings.GetList("favorites")`, unidades fixas, removíveis e de rede.
- [ ] **Step 4:** Rodar. Esperado: `ALL PASS`.
- [ ] **Step 5:** Commit `feat(core): configurações, registro e modelo da lista`.

### Task 15: Medidor de desempenho

**Files:**
- Create: `bench\Bench.cs`, `docs\METAS-FASE1.md`

**Interfaces:**
- Consumes: `CopyQueue`, `JobSpec`, `FsLocation`.
- Produces: `bin\PathGridBench.exe <pastaOrigem> <pastaDestino> [grande|pequenos|todos]`, que imprime uma tabela e sai com código 0.

- [ ] **Step 1:** Implementar. O conjunto `grande` são 4 arquivos de 1 GB com dados aleatórios; `pequenos` são 10.000 arquivos de 100 KB em 100 pastas. Para cada conjunto mede, com o destino limpo a cada rodada: PathGrid (motor sem interface), `robocopy /E /J /NFL /NDL /NP` (só no `grande`) e o motor do Explorer via `IFileOperation` (`SetOperationFlags(FOF_NO_UI)`, `CopyItem`, `PerformOperations`, numa thread STA; a interface COM é declarada no próprio `Bench.cs`). Mede também M1: tempo entre `Enqueue` e o primeiro `BytesDone > 0` no conjunto `pequenos`.
- [ ] **Step 2:** Conferir que E: e D: têm pelo menos 12 GB livres cada. Rodar `cmd /c build.cmd bench` e `bin\PathGridBench.exe E:\teste\pg-bench\src D:\teste\pg-bench\dst todos`. Esperado: tabela com MB/s e segundos para cada linha.
- [ ] **Step 3:** Gravar os números em `docs\METAS-FASE1.md`, comparando com M1 (menos de 1 s), M3 (pelo menos 95% do `robocopy /J`) e M4 (tempo menor ou igual ao do Explorer; alvo 1,5 vez).
- [ ] **Step 4:** Se M3 ou M4 não forem atingidas, ajustar só `src\Core\Tuning.cs`, repetir e registrar cada tentativa. Se continuar abaixo, registrar o número e a causa provável no mesmo arquivo e seguir (o design manda relatar, não esconder).
- [ ] **Step 5:** Apagar `E:\teste\pg-bench` e `D:\teste\pg-bench`. Commit `feat(bench): medidor das metas M1, M3 e M4 com os números obtidos`.

**Ponto de verificação:** ao fim do Bloco B, informar ao Leandro os números de `docs\METAS-FASE1.md` antes de começar a interface.

---

## Bloco C — Interface

A verificação das tarefas de interface usa a compilação `dev` com um condutor de teste (Tarefa 16): `bin\PathGridDev.exe /left=<pasta> /right=<pasta> [/select=<padrão>] [/do=<comando>] /shot=<arquivo.png> /exit`. Ele abre a janela, navega, executa o comando, espera a fila ficar ociosa, salva a imagem da janela e sai com código 0 (ou 1, com a mensagem em `stderr`). Quem executa a tarefa confere o resultado no disco e olha a imagem.

### Task 16: Tema, janela principal e condutor de teste

**Files:**
- Create: `src\UI\Theme.cs`, `src\UI\Controls.cs`, `src\UI\MainForm.cs`, `src\UI\Pane.cs` e `src\UI\QueuePanel.cs` (classes vazias por enquanto), `src\App\DevDriver.cs`
- Modify: `src\App\Program.cs`

**Interfaces:**
- Consumes: `Settings`.
- Produces: `Theme` (mesma API de `BranksOptimizer\src\UI\Theme.cs`: `P`, `S`, `F`, `Semi`, `Icon`, `Hq`, `FillRound`, `DrawRound`, `Glyph`, `Text`, `ApplyWindow`, `NativeTheme`, `Restyle`, `IThemed`, `Changed`), `PControl`, `PButton`, `MenuRenderer` (de `Controls\Basic.cs`). `public sealed class MainForm : Form { public Pane LeftPane, RightPane; public Pane Active { get; } public Pane Other { get; } public QueuePanel Queue; public void SetActive(Pane p); public void Status(string message); }`. Nesta tarefa `Pane` e `QueuePanel` são painéis vazios com esses nomes; ganham conteúdo nas tarefas 17, 18 e 22.

- [ ] **Step 1:** Copiar `Theme.cs` e, de `Basic.cs`, `PControl`, `PButton`, `UI` e `MenuRenderer`. Trocar o namespace, remover `Wordmark`, `LogoFull`, `Logo`, `GradAt` e os gradientes (botão primário em cor sólida `P.Blue`), ler o ícone de `pathgrid.ico`.
- [ ] **Step 2:** Paleta escura: `Bg #1E1F22`, `Side #232428`, `Card #25262A`, `CardHi #2F3A55`, `Border #34363A`, `Input #1A1B1E`, `Text #E6E6E6`, `Text2 #A9ABB0`, `Text3 #8B8D93`, `Blue #2F6FED`, `Ok #3ECF6E`, `Danger #FF5A5A`, mais o campo novo `Warn #FFD166`. Paleta clara: `Bg #F3F4F6`, `Side #FFFFFF`, `Card #FFFFFF`, `CardHi #DCE7FF`, `Border #D9DCE1`, `Input #FFFFFF`, `Text #1B1D21`, `Text2 #555A63`, `Text3 #7C828C`, `Blue #2563EB`, `Ok #16A34A`, `Danger #DC2626`, `Warn #B45309`. Tema inicial: `Settings.Get("theme", "")`; vazio segue o Windows (`AppsUseLightTheme` em `HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize`). O botão de tema alterna e grava a escolha (`dark` ou `light`) em `theme`.
- [ ] **Step 3:** `MainForm`: barra de comandos no topo (altura `S(44)`) com os botões `Copiar → F5`, `Mover → F6`, `Renomear F2`, `Nova pasta F7`, `Excluir` e, à direita, o botão de tema; dois `Pane` separados por uma divisória arrastável; `QueuePanel` embaixo; barra de estado de uma linha. Guarda e restaura tamanho, posição, estado maximizado e posição da divisória em `Settings` (`window`, `splitter`). Tamanho mínimo `S(900)` por `S(560)`.
- [ ] **Step 4:** `DevDriver` (só com `#if DEV`): interpreta `/left=`, `/right=`, `/select=`, `/do=`, `/shot=`, `/exit` e `/theme=`. Nesta tarefa funcionam `/shot=`, `/exit` e `/theme=`; os demais entram nas tarefas 18 e 19. A captura da janela segue o padrão do `ShotFile` em `BranksOptimizer\src\UI\MainForm.cs`.
- [ ] **Step 5:** Rodar `cmd /c build.cmd dev` e `bin\PathGridDev.exe /shot=bin\t16-escuro.png /exit`, depois com `/theme=light /shot=bin\t16-claro.png`. Esperado: código 0 e as duas imagens mostrando barra de comandos, dois painéis vazios e a faixa da fila, nas cores das paletas.
- [ ] **Step 6:** Commit `feat(ui): tema, janela principal e condutor de teste`.

### Task 17: Lista de arquivos

**Files:**
- Create: `src\UI\FileList.cs`, `src\Shell\Icons.cs`
- Modify: `src\UI\Pane.cs` (ligação provisória da lista, substituída na Tarefa 18)

**Interfaces:**
- Consumes: `ListModel`, `Item`, `Format`, `Theme`.
- Produces:

```csharp
public static class Icons { public static Image Small(Item item); }      // cache por extensão; pastas e unidades têm ícone próprio
public sealed class FileList : ListView, IThemed {
    public ListModel Model { get; }
    public void Reload();                          // depois de Model.Apply(): ajusta VirtualListSize e redesenha
    public IList<Item> SelectedItemsList { get; }
    public Item FocusedItemOrNull { get; }
    public void SelectByName(string name);         // seleciona, foca e rola até o item
    public void SelectMatching(string pattern);    // curingas * e ?
    public void SelectAll();                       // também em Ctrl+A
    public event Action<Item> ItemActivated;       // Enter ou duplo clique
    public event Action<SortKey, bool> SortChanged;
}
```

- [ ] **Step 1:** Implementar a partir de `BranksOptimizer\src\UI\Controls\PList.cs`: `VirtualMode = true`, desenho próprio, altura de linha `S(26)`. Colunas `Nome`, `Tamanho`, `Data de modificação`, `Tipo`. Tamanho alinhado à direita por `Format.Size`, vazio para pastas. Data no formato `dd/MM/yyyy HH:mm` em hora local. Tipo é a extensão em maiúsculas sem o ponto, ou `Pasta`. Itens `CloudOnly` mostram o glifo de nuvem depois do nome; itens `Hidden` usam `P.Text3`. Clique no cabeçalho troca a ordenação e dispara `SortChanged`.
- [ ] **Step 2:** `Icons.Small` usa `SHGetFileInfoW` com `SHGFI_USEFILEATTRIBUTES | SHGFI_ICON | SHGFI_SMALLICON`, em cache por extensão. Para `.exe`, `.lnk` e `.ico` devolve o ícone genérico na hora e carrega o verdadeiro numa thread, só para linhas visíveis, invalidando a linha quando chega. Nunca para itens `CloudOnly`.
- [ ] **Step 3:** Ligar provisoriamente um `FileList` ao painel esquerdo, carregando `C:\Windows\System32` por `FsLocation` numa thread. Rodar `bin\PathGridDev.exe /shot=bin\t17.png /exit`. Esperado: a imagem mostra a lista com ícones, colunas preenchidas e pastas primeiro.
- [ ] **Step 4:** Verificação da meta M5: criar `E:\teste\pg-100k` com 100.000 arquivos vazios; medir com `Stopwatch` no modo `dev` o tempo entre iniciar a listagem e a primeira pintura com dados; gravar em `docs\METAS-FASE1.md`. Esperado: menos de 1 s. Se não atingir com o `ListView`, registrar o número e a causa e avisar o Leandro: a troca por um controle desenhado à mão (mesma API pública de `FileList`) vira uma tarefa extra. Apagar `E:\teste\pg-100k`.
- [ ] **Step 5:** Commit `feat(ui): lista virtual de arquivos com ícones`.

### Task 18: Painel — navegação

**Files:**
- Create: `src\UI\AddressBar.cs`
- Modify: `src\UI\Pane.cs` (a classe ganha o conteúdo)
- Modify: `src\UI\MainForm.cs`, `src\App\DevDriver.cs`

**Interfaces:**
- Consumes: `FileList`, `ListModel`, `Roots`, `FsLocation`, `PathUtil.NearestExisting`, `UsbSpeed`, `Settings`.
- Produces:

```csharp
public sealed class Pane : Panel, IThemed {
    public string CurrentPath { get; }             // "" = Este Computador
    public ILocation Provider { get; }             // FsLocation.Instance nesta fase
    public void Navigate(string path);             // assíncrono; guarda no histórico
    public void Back(); public void Forward(); public void Up(); public void Reload();
    public FileList List { get; }
    public IList<Item> Selection { get; }
    public bool IsLoading { get; }
    public event Action Activated;                 // ganhou o foco
    public event Action Loaded;                    // terminou de listar
}
```

- [ ] **Step 1:** `AddressBar`: trilha clicável (`C: › OneDrive › Fotos`), com o primeiro trecho `Este Computador`; `Ctrl+L` ou clique na área vazia troca por uma caixa de texto com autocompletar de subpastas; `Enter` navega, `Esc` desiste. Botões voltar, avançar e subir à esquerda. Ao lado da trilha, o selo de `UsbSpeed.ForDrive` quando `IsUsb` (texto do `Label`, cor `P.Warn` quando `SpeedCode <= 2`), lido numa thread. Com `SpeedCode <= 2` e `PortHasUsb3`, a dica do selo diz `Esta porta aceita USB 3. O cabo ou o aparelho está limitando a velocidade.`
- [ ] **Step 2:** `Pane.Navigate`: lista numa thread com `CancellationToken` (cancela a listagem anterior), entrega blocos ao `ListModel` e redesenha no máximo a cada 100 ms. Caminho `""` mostra `Roots.List()`; nas unidades, a coluna de tamanho tem uma barra fina de ocupação e o texto `412 GB livres de 930 GB`. Em falha de listagem, navega para `PathUtil.NearestExisting` e mostra a mensagem na barra de estado (Review Focus 3).
- [ ] **Step 3:** Histórico por painel: `Alt+←`, `Alt+→`, `Backspace` (sobe), `Ctrl+R` (recarrega). Ao subir, a pasta de onde se veio fica selecionada.
- [ ] **Step 4:** Atualização automática: `FileSystemWatcher` na pasta atual; mudanças são agrupadas por 300 ms e recarregam a lista preservando seleção e rolagem. Se a pasta atual sumir, aplica a regra do Step 2.
- [ ] **Step 5:** Filtro: digitar com a lista em foco abre a caixa de filtro no rodapé do painel e aplica `Model.Filter`; `Esc` limpa. `Ctrl+H` alterna `ShowHidden` (persistido em `showHidden`). Linha de estado do painel: `N itens`, ou `N selecionados · <tamanho>`, e nas unidades `· X livres`.
- [ ] **Step 6:** `MainForm`: `Tab` alterna o painel ativo; o ativo tem uma linha `P.Blue` de `S(2)` no topo. Ao abrir, cada painel navega para `Settings.Get("left"/"right", "")`; ao fechar, grava. `DevDriver`: `/left=`, `/right=` e `/select=` passam a funcionar e esperam `Loaded`.
- [ ] **Step 7:** Verificar: `bin\PathGridDev.exe /left=C:\Windows /right= /shot=bin\t18.png /exit`. Esperado: esquerda com `C:\Windows`, direita com Este Computador mostrando C:, D: e E: com espaço livre. Depois `bin\PathGridDev.exe /left=C:\pasta-que-nao-existe\x /shot=bin\t18b.png /exit`. Esperado: código 0 e o painel em `C:\`.
- [ ] **Step 8:** Commit `feat(ui): painel com trilha, histórico, atualização automática e filtro`.

### Task 19: Comandos de arquivo

**Files:**
- Create: `src\UI\Commands.cs`, `src\UI\Dialogs.cs`, `src\Shell\ShellOpen.cs`
- Modify: `src\UI\MainForm.cs`, `src\UI\Pane.cs`, `src\App\DevDriver.cs`

**Interfaces:**
- Consumes: `CopyQueue.Instance`, `InstantOps`, `UndoStack.Instance`, `JobSpec`, `Pane`, `Settings`.
- Produces:

```csharp
public static class ShellOpen { public static void Open(string path); public static void Properties(string path); }
public static class Commands {
    public static void CopyToOther(MainForm f, bool withOptions);   // F5 / Shift+F5
    public static void MoveToOther(MainForm f, bool withOptions);   // F6 / Shift+F6
    public static void Rename(MainForm f);                          // F2
    public static void NewFolder(MainForm f);                       // F7 e Ctrl+Shift+N
    public static void Delete(MainForm f, bool permanent);          // Del / Shift+Del
    public static void Undo(MainForm f);                            // Ctrl+Z
    public static void Open(MainForm f, Item item);
    public static Job Start(MainForm f, JobSpec spec);              // enfileira; ao terminar, empilha o diário em UndoStack e registra em Log
}
public static class Dialogs {
    public static bool CopyOptions(IWin32Window owner, JobSpec spec);   // edita DestDir, Policy e Verify
    public static bool Confirm(IWin32Window owner, string title, string text, string okLabel);
}
```

- [ ] **Step 1:** `Commands.Start` é o único ponto que cria trabalhos: aplica os padrões `verifyDefault` e `conflictDefault`, chama `CopyQueue.Instance.Enqueue`, e quando o trabalho chega a `Finished` ou `Cancelled` empilha `job.Journal` em `UndoStack` (uma vez só por trabalho; diário vazio é ignorado) e chama `Log.JobDone`. Trabalhos instantâneos mostram o resultado na barra de estado (ex.: `Movidos 3 itens.`).
- [ ] **Step 2:** `CopyToOther` e `MoveToOther` usam a seleção do painel ativo e a pasta do outro. Se o outro painel está em Este Computador, a barra de estado mostra `Escolha uma pasta no outro painel.` e nada acontece. Sem `withOptions` começam sem diálogo. Com `withOptions`, chamam `Dialogs.CopyOptions` e só enfileiram se ele devolver verdadeiro; nesta tarefa `CopyOptions` devolve verdadeiro sem abrir janela, e ganha a janela na Tarefa 23.
- [ ] **Step 3:** `Rename`: edição no lugar do item em foco (mesmo com vários selecionados; o diálogo de lote é da fase 4), com o nome sem a extensão selecionado; usa `InstantOps.Rename`; nome existente mostra `Já existe um item com esse nome.` na barra de estado e mantém a edição. `NewFolder`: cria `Nova pasta` com `InstantOps.NewFolder` e entra em edição do nome. Os dois empilham o diário.
- [ ] **Step 4:** `Delete`: sem `permanent`, envia para a Lixeira sem perguntar. Com `permanent`, ou onde `CanRecycle` é falso, pede confirmação: título `Excluir definitivamente`, texto `Excluir N itens de forma definitiva? Isso não pode ser desfeito.`, botão `Excluir`.
- [ ] **Step 5:** `Undo`: chama `UndoStack.Instance.UndoLast(CopyQueue.Instance, false)`; se `NeedsPermanentConfirm`, pergunta `Este local não tem Lixeira. Apagar de vez o que foi copiado?` e repete com `true`; mostra `Message` na barra de estado; se houver `FollowUp`, ele já está na fila.
- [ ] **Step 6:** `Open`: pasta ou atalho para pasta navega; o resto usa `ShellExecuteExW` com o verbo padrão.
- [ ] **Step 7:** Ligar teclas e botões da barra; `Alt+Enter` abre `ShellOpen.Properties` do item em foco. `DevDriver`: `/do=` aceita `copy`, `move`, `delete`, `undo`, `newfolder:<nome>` e `rename:<novo>`; pode aparecer várias vezes e os comandos rodam na ordem, cada um esperando `CopyQueue.Instance.WaitIdle`.
- [ ] **Step 8:** Verificar com pastas temporárias `A` (3 arquivos) e `B` (vazia), conferindo no disco depois de cada comando:
  - `/left=A /right=B /select=* /do=copy` → B tem os 3 arquivos.
  - `/left=A /right=B /select=* /do=copy` de novo → nada muda e as datas dos arquivos de B não mudam.
  - `/left=B /right=A /select=*.txt /do=delete` → os `.txt` somem de B.
  - `/left=A /right=B /do=newfolder:Teste` → existe `A\Teste`.
  - `/left=A /right=B /select=* /do=move` → A sem os arquivos, B com eles.
  - Voltar os arquivos para A e rodar `/left=A /right=B /select=* /do=move /do=undo` → os arquivos estão de novo em A e B não os tem.
  - `/left=A /right=B /select=* /do=delete /do=undo` → os arquivos continuam em A (voltaram da Lixeira).
- [ ] **Step 9:** Commit `feat(ui): copiar, mover, renomear, nova pasta, excluir e desfazer`.

### Task 20: Área de transferência e arrastar e soltar

**Files:**
- Create: `src\Shell\ClipboardFiles.cs`
- Modify: `src\UI\Commands.cs`, `src\UI\FileList.cs`, `src\UI\Pane.cs`, `src\App\DevDriver.cs`

**Interfaces:**
- Produces:

```csharp
public static class ClipboardFiles {
    public static void Set(IList<string> paths, bool cut);            // FileDrop + "Preferred DropEffect" (2 = mover, 5 = copiar)
    public static bool TryGet(out IList<string> paths, out bool cut);
    public static IDataObject ForDrag(IList<string> paths);
}
// em Commands:
public static void ClipboardCopy(MainForm f, bool cut);   // Ctrl+C / Ctrl+X
public static void Paste(MainForm f);                     // Ctrl+V na pasta do painel ativo
public static void Drop(MainForm f, Pane target, string targetDir, IList<string> paths, bool move);
```

- [ ] **Step 1:** Implementar `ClipboardFiles`. `Paste` cria um trabalho de copiar ou de mover conforme `cut`; depois de um colar de recorte, a área de transferência é esvaziada. Sem arquivos na área de transferência, a barra de estado mostra `Não há arquivos para colar.`
- [ ] **Step 2:** Arrastar: `FileList` inicia `DoDragDrop` com `ForDrag` e efeitos copiar e mover. Soltar: cada painel aceita `FileDrop`; o destino é a pasta sob o cursor ou a pasta do painel. Efeito padrão: mover no mesmo volume, copiar entre volumes; `Ctrl` força copiar; `Shift` força mover. Soltar um item sobre a própria pasta de origem com efeito mover não faz nada.
- [ ] **Step 3:** `DevDriver`: `/do=clipcopy`, `/do=clipcut` e `/do=paste`.
- [ ] **Step 4:** Verificar: `/left=A /select=* /do=clipcopy /exit` e, no PowerShell, `Get-Clipboard -Format FileDropList` lista os arquivos de A. Depois `Set-Clipboard -Path <arquivo de fora>` e `/left=B /do=paste` → o arquivo aparece em B.
- [ ] **Step 5:** Acrescentar ao roteiro `docs\TESTES-FASE1.md` os casos manuais: copiar no Explorer e colar no PathGrid; recortar no PathGrid e colar no Explorer; arrastar entre os painéis com e sem `Ctrl`/`Shift`; arrastar do Explorer para um painel; arrastar de um painel para a Área de Trabalho.
- [ ] **Step 6:** Commit `feat(ui): área de transferência e arrastar e soltar compatíveis com o Explorer`.

### Task 21: Menu de botão direito do Windows

**Files:**
- Create: `src\Shell\ShellMenu.cs`
- Modify: `src\UI\FileList.cs`, `src\UI\Pane.cs`

**Interfaces:**
- Produces: `public static class ShellMenu { public static bool ShowForItems(Control owner, Point screen, IList<string> paths); public static bool ShowForBackground(Control owner, Point screen, string dir); public static Func<string, bool> VerbHandler; }`. Os dois devolvem o controle quando o menu fecha, nunca lançam exceção e devolvem `false` quando o menu do Windows não pôde ser montado (o `Pane` mostra então o menu próprio). `VerbHandler` recebe o verbo canônico do comando escolhido; se devolver `true`, o comando não é repassado ao Windows (o `Pane` encaminha `delete`, `rename`, `cut`, `copy` e `paste` aos comandos do programa, para passarem pelo motor e pelo desfazer).

- [ ] **Step 1:** Implementar com `SHParseDisplayName`, `SHBindToParent`, `IShellFolder.GetUIObjectOf(IContextMenu)`, `QueryContextMenu` com `CMF_NORMAL | CMF_EXTENDEDVERBS` quando `Shift` está pressionado, `TrackPopupMenuEx` e `InvokeCommand`. As mensagens `WM_INITMENUPOPUP`, `WM_DRAWITEM`, `WM_MEASUREITEM` e `WM_MENUCHAR` são repassadas a `IContextMenu2`/`IContextMenu3` por um `NativeWindow` temporário. Itens de pastas diferentes: usa só os da pasta do primeiro. Menu de fundo: `IShellFolder.CreateViewObject(IContextMenu)`.
- [ ] **Step 2:** Tudo dentro de `try/catch`: se o menu do Windows falhar, registra em `Log.Error` e mostra um `ContextMenuStrip` próprio com `Abrir`, `Copiar`, `Recortar`, `Colar`, `Renomear`, `Excluir`, `Propriedades`, usando `MenuRenderer`.
- [ ] **Step 3:** Ligar: botão direito num item (seleciona antes, se não estava selecionado) chama `ShowForItems`; no vazio chama `ShowForBackground`. Depois que o menu fecha, o painel recarrega.
- [ ] **Step 4:** Compilar `dev` e confirmar que abre sem erro: `bin\PathGridDev.exe /left=C:\Windows /shot=bin\t21.png /exit` com código 0. O menu em si só dá para conferir à mão; acrescentar ao roteiro: botão direito em arquivo mostra `Abrir com`, `Enviar para`, `Propriedades` e as entradas do 7-Zip (se instalado); `Propriedades` abre a janela do Windows; botão direito no vazio mostra `Novo`.
- [ ] **Step 5:** Commit `feat(shell): menu de botão direito do Windows com alternativa própria`.

### Task 22: Painel da fila

**Files:**
- Modify: `src\UI\QueuePanel.cs` (a classe ganha o conteúdo)
- Modify: `src\UI\MainForm.cs`, `src\App\DevDriver.cs` (opção `/shotAfterMs=<ms>`: salva uma imagem extra, com sufixo `-meio`, esse tempo depois do último `/do=`)

**Interfaces:**
- Consumes: `CopyQueue.Instance`, `Job.Snapshot`, `Format`.
- Produces: `public sealed class QueuePanel : PControl { public void Bind(CopyQueue queue); public event Action<Job> DetailsRequested; }`.

- [ ] **Step 1:** Um temporizador de 100 ms lê `queue.Jobs` e `Snapshot()` e redesenha só se algo mudou. `Changed` da fila apenas marca que precisa redesenhar (vem de outra thread). Sem trabalhos, o painel tem altura zero.
- [ ] **Step 2:** Cada trabalho ocupa uma linha de `S(48)`:
  - 1ª linha de texto: `Copiando <Title>` (ou `Movendo`, `Excluindo`), barra de progresso (por bytes; por arquivos enquanto `BytesTotal` for zero) e `412 de ~1.900` enquanto `Counting`, `412 de 1.900` depois.
  - 2ª linha: `34 MB/s · ~1h40`, com `(ajustando)` enquanto `Counting`; depois `· iguais: N · conflitos: N · erros: N` só para os valores maiores que zero.
  - Estados: `Na fila` (com `(espera F:\)` quando `queue.BlockedOn` não é nulo), `Pausado`, `Aguardando o dispositivo`, `Concluído`, `Cancelado`. `Warning` aparece em `P.Warn`.
  - Botões: pausar ou retomar, cancelar; nos enfileirados também subir, descer e `Iniciar agora`; nos concluídos `Detalhes` e dispensar.
- [ ] **Step 3:** Um trabalho concluído encolhe para uma linha de `S(26)` com o resumo (`Concluído: 1.900 copiados · iguais: 120 · 34 MB/s · 4 min`) e fica até ser dispensado, como manda o design. Para não acumular: o botão `Limpar concluídos`, no topo da fila, dispensa todos os que não têm conflitos nem erros, e só os 5 mais recentes desses ficam (os mais antigos são dispensados sozinhos). Os que têm conflitos ou erros ficam sempre, com `Detalhes` destacado.
- [ ] **Step 4:** Fechar a janela com `queue.HasActive`: pergunta `Há cópias em andamento. Cancelar as cópias e sair?` com os botões `Cancelar cópias e sair` e `Continuar copiando`.
- [ ] **Step 5:** Vigia da meta M2 (só `#if DEV`): uma thread posta um `BeginInvoke` a cada 50 ms e registra em `Log.Info("ui-stall", ...)` quando a resposta demora mais de 100 ms.
- [ ] **Step 6:** Verificar: criar `A` com 2.000 arquivos de 1 MB; rodar `bin\PathGridDev.exe /left=A /right=B /select=* /do=copy /shot=bin\t22.png /exit`. Esperado: B completo, a imagem mostra a linha `Concluído` do trabalho e o registro não tem linhas `ui-stall`. Com `/shotAfterMs=1500`, a imagem `bin\t22-meio.png` mostra a linha do trabalho com barra, contagem e velocidade.
- [ ] **Step 7:** Commit `feat(ui): painel da fila com progresso, pausa, ordem e vigia de travamento`.

### Task 23: Conflitos, erros e opções de cópia

**Files:**
- Modify: `src\UI\Dialogs.cs`, `src\UI\MainForm.cs`, `src\UI\QueuePanel.cs`

**Interfaces:**
- Consumes: `Job.PendingConflicts`, `Job.PendingErrors`, `Job.Resolve`, `Job.RetryErrors`, `Job.DismissErrors`, `CopyQueue.Requeue`, `ILocation.CanRecycle`.
- Produces: `public static void Dialogs.JobDetails(IWin32Window owner, Job job, CopyQueue queue);`, aberto por `QueuePanel.DetailsRequested`.

- [ ] **Step 1:** `JobDetails`, aba `Conflitos`: lista com `Nome`, e para origem e destino o tamanho e a data. Botões `Substituir`, `Pular`, `Manter os dois` e `Substituir se for mais novo`, que agem sobre os selecionados; `Selecionar todos`. Cada ação chama `job.Resolve` e, ao fechar a janela, `queue.Requeue(job)` se algo foi resolvido.
- [ ] **Step 2:** Quando algum selecionado está em local onde `CanRecycle` é falso, `Substituir` mostra antes: `Este local não tem Lixeira. A substituição não poderá ser desfeita.` com os botões `Substituir` e `Voltar`.
- [ ] **Step 3:** Aba `Erros`: lista com `Nome` e `Motivo`; botões `Tentar de novo` (`RetryErrors` e `Requeue`) e `Ignorar` (`DismissErrors`). Aba `Resumo`: copiados, iguais, conflitos, erros, atalhos de sistema pulados, velocidade média e tempo.
- [ ] **Step 4:** `Dialogs.CopyOptions` (aberto por `Shift+F5` e `Shift+F6`): campo `Destino`, opção `Se já existir` (`Decidir no final`, `Pular`, `Substituir`, `Manter os dois`), caixa `Conferir depois de copiar`, caixa `Usar como padrão` (grava `conflictDefault` e `verifyDefault`).
- [ ] **Step 5:** Verificar com o condutor: preparar `A` e `B` com 2 arquivos de mesmo nome e conteúdo diferente; `/left=A /right=B /select=* /do=copy /shot=bin\t23.png /exit`. Esperado: B inalterado e a imagem mostra o trabalho com `conflitos: 2` e o botão `Detalhes`. Acrescentar ao roteiro manual: abrir Detalhes, substituir um, pular o outro, conferir no disco, `Ctrl+Z` e conferir que o substituído voltou.
- [ ] **Step 6:** Commit `feat(ui): detalhes do trabalho com conflitos, erros e opções de cópia`.

### Task 24: Favoritos, roteiro de teste e fechamento da fase

**Files:**
- Modify: `src\UI\Commands.cs`, `src\UI\MainForm.cs`, `docs\TESTES-FASE1.md`, `docs\METAS-FASE1.md`
- Create: `README.md`

**Interfaces:**
- Produces: `Commands.AddFavorite(MainForm f)` (`Ctrl+D`: acrescenta a pasta do painel ativo a `favorites`; se já está, a barra de estado mostra `Esta pasta já está nos favoritos.`) e um botão de favoritos na barra de comandos, que abre um menu com os favoritos e `Remover dos favoritos` no botão direito.

- [ ] **Step 1:** Implementar os favoritos. Eles também aparecem em Este Computador (já vêm de `Roots.List`).
- [ ] **Step 2:** Completar `docs\TESTES-FASE1.md` no padrão de `BranksOptimizer\docs\TESTES-ADMIN.md`: uma lista de casos com passos e resultado esperado, cobrindo tudo o que só se confere à mão (menu do Windows, arrastar e soltar, área de transferência com o Explorer, renomear no lugar, filtro ao digitar, marcador de arquivo só na nuvem numa pasta do OneDrive, selo USB com pendrive, tema claro e escuro, fechar com cópia ativa, pausar e retomar, remover o pendrive durante uma cópia, e copiar um arquivo grande para uma pasta do OneDrive conferindo que o `.tmp` não é enviado para a nuvem enquanto a cópia roda). Marcar como "não testado em aparelho real": HD mecânico e pasta de rede.
- [ ] **Step 3:** Medir e registrar em `docs\METAS-FASE1.md` as metas que faltam: M2 (nenhuma linha `ui-stall` numa cópia de 10.000 arquivos e numa pasta de 100.000), o tempo até a janela visível, medido 3 vezes e anotado como "a quente" (só como referência: a meta M6 pertence à fase 2), M7 (memória em repouso e com duas pastas de 100.000 itens, pelo `Get-Process`), M8 (lista dos testes de mover e conflito que passam).
- [ ] **Step 4:** `README.md` curto: o que é, como compilar (`build.cmd`), como testar, onde estão o design e o plano, e o que a fase 1 não tem (instalador, opção de padrão, celulares, abas, miniaturas, busca, renomear em lote, comparar pastas, zip).
- [ ] **Step 5:** Rodar `cmd /c build.cmd`, `cmd /c build.cmd test` e `cmd /c build.cmd dev`. Esperado: os três sem erro e `ALL PASS`.
- [ ] **Step 6:** Commit `docs: roteiro de teste, metas medidas e README da fase 1`.

**Entrega da fase:** informar ao Leandro o caminho de `bin\PathGrid.exe`, os números de `docs\METAS-FASE1.md` (incluindo as metas não atingidas, se houver) e o roteiro `docs\TESTES-FASE1.md` para ele executar.

---

## Fora deste plano

Ficam para os planos das fases 2, 3 e 4 do design: instalador, opção de gerenciador padrão, instância única, segundo plano, repetir como administrador, celulares, abas, miniaturas, busca em subpastas, renomear em lote, comparar pastas e zip.

A declaração do que cada provedor de lugar suporta (seção 7.1 do design) entra junto com o primeiro provedor somente leitura, na fase 3. Nesta fase só existe `FsLocation`, e `ILocation` tem apenas `CanRecycle`.
