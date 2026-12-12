namespace PathGrid.Core
{
    // Todas as constantes de ajuste do projeto ficam aqui.
    public static class Tuning
    {
        public const int LargeFile = 16 * 1024 * 1024;
        public const int Block = 1024 * 1024;
        public const int SectorAlign = 4096;   // E/S sem cache: tamanhos e posições múltiplos disto (Block é múltiplo)
        public const int PipelineBlocks = 8;
        // Arquivo grande vindo de SSD: pedidos de leitura de Block bytes em andamento ao mesmo tempo. Limite da leitura à
        // frente: ReadAheadRequests × Block = 8 MB por arquivo, devolvidos ao sistema quando o arquivo termina.
        public const int ReadAheadRequests = 8;
        // Leitura cancelada: de quanto em quanto o pedido de cancelamento ao sistema é repetido, para pegar o ReadFile que
        // começou logo depois do primeiro pedido.
        public const int CancelRetryMs = 100;
        // Pilha da thread de cada trabalho da fila. Excluir de vez desce dois quadros por nível de pasta; o caminho mais
        // longo do Windows (32.767 caracteres) dá uns 16 mil níveis, e a pilha comum (1 MB) não chega. Só é reservada:
        // a memória vem conforme o uso.
        public const int JobStackBytes = 16 * 1024 * 1024;
        public const int SmallFile = 1024 * 1024;
        public const int SmallParallel = 4;
        public const int SharedLimit = 3;
        public const int IdenticalToleranceSeconds = 2;
        public const int UndoMax = 20;
        public const int IncompleteNamesShown = 2;   // excluir de vez: pastas incompletas nomeadas no texto da fila; o resto vira "e mais N"
        public const int InstantDeleteMax = 20;
        public const int ListChunk = 512;
        public const int RecycleBatch = 200;
        public const int RecycleScanMarginSeconds = 2;   // folga de relógio ao procurar na Lixeira o que acabou de ser enviado
        // Convenção antiga de temporário ("nome.~pg.tmp"). O gravador de disco usa nomes com GUID (PathUtil.UniqueTemp).
        public const string TempSuffix = ".~pg.tmp";
        // O arquivo antigo posto de lado ao mover substituindo no mesmo volume. Nunca o nome de um temporário de cópia, e
        // não mais longo que TempSuffix.
        public const string AsideSuffix = ".~pg.old";
        // Anotação dos temporários em andamento (TempRegistry), para apagar na abertura as sobras de uma queda
        public const long TempRegistryMaxBytes = 1024 * 1024;   // acima disto o arquivo é refeito só com os que estão abertos
        public const long TempRegistryReadMaxBytes = 16L * 1024 * 1024;   // na limpeza, registro maior que isto não é lido nem usado para apagar nada
        public const int TempRegistryFlushMs = 1000;            // descarga até o disco: no máximo uma a cada tanto
        public const int TempRegistryKeepDays = 30;             // anotação de unidade que não voltou neste prazo é abandonada
        // Fila: por quanto tempo os trabalhos de trás esperam a classificação dos dispositivos de um da frente, para não
        // passar à frente dele só porque a consulta dele demorou um pouco; depois disso, seguem sem ele.
        public const int QueueResolveGraceMs = 1000;
        public const int DevicePollMs = 2000;    // trabalho à espera de um dispositivo: intervalo entre as consultas
        public const int SpeedWindowMs = 3000;   // janela da velocidade "de agora"
        public const int SpeedSlotMs = 100;      // fatias em que a janela é guardada (SpeedWindowMs é múltiplo)
        public const long LogMaxBytes = 2L * 1024 * 1024;   // acima disto o registro vira .old
        public const int InstancePipeReadMs = 2000;    // canal entre processos: prazo para quem ligou mandar a linha inteira
        public const int InstanceSendMs = 5000;        // segundo processo: quanto esperar o primeiro atender (ele pode estar abrindo)
        public const int ForwardLoopMs = 5000;         // o mesmo endereço repassado ao Explorer e devolvido dentro deste prazo não é repassado de novo
        public const int InstallCloseWaitMs = 15000;   // instalar ou desinstalar: quanto esperar o programa aberto fechar depois do pedido
        public const int SettingsRetryMs = 50;   // settings.json preso por outro programa: espera antes da segunda leitura
        // Lista de arquivos
        public const int ListRedrawMs = 100;          // durante a listagem, no máximo um redesenho a cada tanto
        public const int IconCacheMax = 1000;         // ícones próprios (.exe, .lnk, .ico, unidades) guardados por caminho
        public const int IconPendingMax = 64;         // pedidos de ícone próprio à espera; os mais velhos saem primeiro
        // Painel
        public const int HistoryMax = 50;             // entradas do histórico de voltar/avançar, por painel
        public const int StatusDelayMs = 50;          // a linha de estado espera a seleção parar de mudar antes de se refazer
        public const int WatchDelayMs = 300;          // espera mínima antes de recarregar a pasta que mudou no disco
        public const int SuggestMax = 12;             // linhas visíveis de sugestões na caixa de endereço (o resto rola)
        public const int SuggestListMax = 300;        // sugestões entregues à lista, já filtradas pelo que se digitou
        public const int WatchBufferBytes = 64 * 1024;     // buffer do vigia da pasta aberta
        public const int SelfWatchBufferBytes = 8 * 1024;  // buffer do vigia na pasta-mãe (só o nome da pasta aberta)
        // Área de transferência presa por outro programa: tentativas e intervalo (cerca de meio segundo no total)
        public const int ClipboardTries = 10;
        public const int ClipboardRetryMs = 50;
        public const int ClipboardTimeoutMs = 5000;   // um pedido à área (com quem a preencheu) que passa disto é abandonado
        // Painel da fila
        public const int QueueRefreshMs = 100;        // o painel relê a fila e redesenha (só se algo mudou)
        public const int QueueShowDelayMs = 400;      // um trabalho só aparece depois disto: o instantâneo sai antes
        public const int QueueKeepFinished = 5;       // terminados limpos que ficam; os mais antigos saem sozinhos
        public const double QueueEtaMaxSeconds = 100 * 3600;   // tempo que falta acima disso não é mostrado
        public const int QueueMaxHeightPercent = 40;  // da altura útil da janela; acima disto a fila rola
        // Linha da fila com barra (medidas em pixels a 100%; o painel aplica a escala da tela)
        public const int QueueBarRowHeight = 78;      // altura da linha: nome, barra e números
        public const int QueueBarHeight = 10;         // espessura da barra
        public const int QueueBarGlow = 5;            // até onde o brilho passa da parte preenchida
        public const int QueueBarShineWidth = 120;    // largura do reflexo que corre pela barra
        public const int QueueAnimMs = 33;            // intervalo do relógio do reflexo (uns 30 quadros por segundo)
        public const int QueueShineMs = 1800;         // um ciclo do reflexo: a passada e a pausa até a próxima
        public const int QueueShineRunPercent = 70;   // parte do ciclo em que o reflexo atravessa a barra
        public const float QueueStatFontSize = 12.5f; // velocidade, tempo que falta e percentagem
        public const float QueueDataFontSize = 10.5f; // tamanho copiado, contagem de arquivos e avisos
        public const int DetailsRefreshMs = 500;      // janela de detalhes: relê o resumo e o estado do trabalho
        public const int OptionsRecheckMs = 300;      // opções de cópia: espera a digitação no destino parar antes de consultar a Lixeira
        public const int CloseWaitMs = 10000;         // fechar com trabalho ativo: espera tudo parar; passado isso, pergunta (nunca fecha sozinha)
        public const int CloseSliceMs = 250;          // ao fechar, de quanto em quanto a espera cancela o que entrou na fila
        public const int CloseListMax = 5;            // ao fechar, operações listadas na pergunta; o resto vira "e mais N"
        public const int CloseCheckFailuresMax = 5;   // ao fechar, falhas seguidas de conferir o que roda antes de deixar o dono decidir
        public const int MenuWarmDelayMs = 1500;      // menu do Windows: quanto depois de a janela aparecer as extensões são carregadas de antemão
        public const int BackgroundTickMs = 1000;     // segundo plano: de quanto em quanto o ícone relê o andamento
        public const int BackgroundBalloonMs = 5000;  // segundo plano: quanto o balão pede para ficar na tela
        public const int BackgroundExitMs = 4000;     // segundo plano: do balão de "tudo terminou" até o programa sair
        public const int ElevatedJsonMaxBytes = 4 << 20;   // repetição como administrador: tamanho máximo do pedido
        public const int ElevatedItemsMax = 100000;   // repetição como administrador: itens num pedido
        public const int ElevatedPathMax = 32767;     // repetição como administrador: caracteres num caminho do pedido
        public const int ElevatedPollMs = 200;        // repetição como administrador: de quanto em quanto a cópia elevada olha o pedido de cancelar
        public const int EndSessionLogMs = 2000;      // o Windows encerrando a sessão: espera máxima para gravar o que ficou para trás
        public const int StallProbeMs = 50;           // vigia da meta M2 (só na versão de desenvolvimento)
        public const int StallLimitMs = 100;
        public const int StallSampleMs = 10;          // vigia: de quanto em quanto olha a etapa em curso enquanto espera a resposta
        public const int StageLogMs = 20;             // etapa da interface que leva isto ou mais vai para o registro (desenvolvimento)
        public const int StageRing = 512;             // últimas etapas guardadas para explicar uma travada
        public const long StackCaptureNoGcBytes = 16L << 20;   // captura da pilha da interface: região sem coleta (desenvolvimento)
        public const double IconStageKeepMs = 1;      // o ícone de uma linha só entra no anel se levou isto ou mais (desenvolvimento)
        public const int SortSyncMax = 20000;         // até isto o clique no cabeçalho ordena na hora; acima, fora da interface
        public const int MarkSliceMs = 20;            // marcar muitas linhas: quanto cada fatia pode levar na thread da interface
        public const int StatusSumMax = 5000;         // linha de estado: até isto de selecionados o tamanho é somado na hora; acima, em fatias
        public const int StatusSliceMs = 8;           // linha de estado: quanto cada fatia da soma pode levar
        public const int RowEditMax = 64;             // releitura com até isto de linhas entrando e saindo: desloca as linhas (~0,5 ms cada) em vez de remarcar a seleção
        public const int DeviceCallTimeoutMs = 30000;    // aparelho (celular): um pedido sem resposta por isto vira erro
        public const int DeviceEnumTimeoutMs = 180000;   // aparelho: o mesmo para a lista de uma pasta (milhares de fotos demoram)
        public const int DeviceListTimeoutMs = 4000;     // aparelho: a lista de aparelhos de "Este Computador" e da barra lateral
        public const int DeviceWaitSliceMs = 100;        // aparelho: de quanto em quanto quem espera um pedido olha o cancelamento
        public const int DeviceCacheMs = 10000;          // aparelho: um "não existe" tirado de uma listagem guardada mais velha que isto é perguntado de novo
        public const int DeviceCacheDirs = 256;          // aparelho: pastas com a listagem guardada (nome → identificador do objeto)
        public const int DeviceReadChunk = 256 * 1024;   // aparelho: bytes por pedido de leitura ou gravação quando ele não sugere um tamanho
        public const int DeviceChunkMax = 1024 * 1024;   // aparelho: teto para o tamanho que ele sugere
        public const int DeviceEnumBatch = 128;          // aparelho: identificadores pedidos de cada vez
        public const int DeviceListFlushMs = 250;        // aparelho: a listagem entrega o que já leu a cada tanto, sem esperar encher um bloco
        public const int DeviceChangeDelayMs = 700;      // aparelho ligado ou tirado: espera antes de reler (o Windows avisa várias vezes seguidas)
        // ZIP
        public const long ZipExpandFreeBytes = 1L << 30;   // extrair: até isto de dados declarados o ZIP nunca é recusado pelo limite de expansão
        public const int ZipMaxExpandRatio = 100;          // extrair: acima do piso, recusa o ZIP que declara mais que isto vezes o próprio tamanho
        public const int ZipMaxEntries = 500000;           // extrair: acima disto de entradas declaradas o ZIP é recusado antes de ser lido
        public const int ZipOpenMax = SmallParallel;       // extrair: quantas aberturas do mesmo ZIP ficam guardadas entre um arquivo e outro
        public const int ZipCopyBuffer = 64 * 1024;        // compactar: bytes entregues de cada vez ao compactador
        // Renomear em lote
        public const int RenameRegexTimeoutMs = 100;       // expressão regular: tempo máximo num nome só
        public const int RenameRegexBudgetMs = 1500;       // expressão regular: tempo máximo na prévia inteira
        public const int RenameDigitsMax = 9;              // numeração: dígitos (zeros à esquerda) no máximo
        public const int RenamePreviewDelayMs = 120;       // diálogo: espera a digitação parar antes de refazer a prévia de um lote grande
        public const int RenamePreviewSyncMax = 2000;      // diálogo: até isto de itens a prévia é refeita a cada tecla
        public const string RenameTempMark = ".~renomeando-";   // nome intermediário das trocas entre itens do lote
        // Comparar pastas
        public const int CompareDateToleranceSeconds = 2;  // datas a até isto uma da outra contam como iguais (FAT e exFAT guardam de 2 em 2 s)
        public const int CompareHourShiftMaxHours = 26;    // opção do fuso: até quantas horas inteiras de diferença são aceitas (de UTC-12 a UTC+14)
        public const long CompareNoCacheBytes = LargeFile; // conteúdo: arquivo deste tamanho ou maior é lido sem o cache do Windows
        public const int CompareProgressMs = 200;          // de quanto em quanto a linha de estado relê o andamento da comparação
        // Busca
        public const int SearchMaxResults = 100000;        // a busca para ao juntar isto de resultados (e diz que parou no limite)
        public const int SearchProgressMs = 200;           // de quanto em quanto a linha da busca relê as pastas vistas e puladas
        public const int SearchSkippedKept = 50;           // pastas puladas guardadas com o motivo, para o registro
        public const int SearchPruneMax = 20000;           // depois de uma operação, até isto de resultados são conferidos (os que sumiram saem da lista)
        // Abas (medidas em pixels a 100%; a faixa aplica a escala da tela)
        public const int TabsMax = 20;                     // abas abertas por painel
        public const int TabsClosedMax = 10;               // abas fechadas guardadas por painel, para reabrir
        public const int TabStripHeight = 30;              // altura da faixa de abas
        public const int TabMinWidth = 96;                 // largura mínima de uma aba; abaixo disto a faixa rola
        public const int TabMaxWidth = 210;                // largura máxima de uma aba
        public const int TabDragStartPx = 6;               // quanto o mouse anda com o botão apertado antes de a aba começar a ser arrastada
        public const int TabHoverSwitchMs = 600;           // arrastando arquivos: parado isto sobre uma aba, ela vem para a frente
        // Ejetar
        public const int EjectReleaseWaitMs = 1500;        // o Windows perguntou se pode remover: espera no máximo isto a listagem, a busca e os vigias soltarem a unidade
        public const int EjectHoldMs = 15000;              // unidade solta sem desfecho (removida ou não) por isto: vale "não foi removida" e as pastas são relidas
        public const int EjectHoldTickMs = 1000;           // de quanto em quanto o prazo acima é conferido
        // Miniaturas e modos com ícones (medidas em pixels a 100%; a lista aplica a escala da tela)
        public const int ThumbLargePx = 96;                // "Ícones grandes": lado da miniatura
        public const int ThumbMediumPx = 48;               // "Ícones médios": lado da miniatura
        public const int ThumbMaxPx = 512;                 // teto do lado da miniatura depois da escala da tela
        public const int TileLargeWidth = 124;             // "Ícones grandes": largura do quadro de um item
        public const int TileMediumWidth = 100;            // "Ícones médios": largura do quadro de um item
        public const int TileLabelHeight = 36;             // altura do nome sob a miniatura (duas linhas)
        public const int TilePad = 6;                      // folga entre a borda do quadro e a miniatura
        public const int TileGap = 4;                      // espaço entre dois quadros vizinhos
        public const long ThumbCacheBytes = 48L << 20;     // miniaturas guardadas em memória, por aba; acima disto as menos usadas saem
        public const long ThumbParkedBytes = 2L << 20;     // o que a aba escondida guarda (a última tela, mais ou menos); o resto é solto
        public const int ThumbEntryBytes = 256;            // custo contado por miniatura além dos pixels (e o de um "sem miniatura")
        public const int ThumbParallel = 3;                // threads das miniaturas (no programa todo) e pedidos a caminho por aba
        public const int ThumbAbandonedMax = 4;            // extrações presas (passaram do prazo e não voltaram), no programa todo: com isto, nenhuma nova começa
        public const int ThumbIdleMs = 30000;              // uma thread de miniaturas sem trabalho por isto termina
        public const int TypeIconExtMax = 4096;            // extensões com o ícone grande já resolvido; acima disto a lista é refeita
        public const int TypeIconMax = 512;                // ícones grandes de tipo guardados (por ícone do sistema e tamanho)
        public const int ThumbTimeoutMs = 8000;            // prazo de uma miniatura; passado, o item fica com o ícone do tipo
        public const int ThumbWatchMs = 250;               // de quanto em quanto a lista confere os prazos das extrações em andamento
    }
}
