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
        public const int DetailsRefreshMs = 500;      // janela de detalhes: relê o resumo e o estado do trabalho
        public const int OptionsRecheckMs = 300;      // opções de cópia: espera a digitação no destino parar antes de consultar a Lixeira
        public const int CloseWaitMs = 10000;         // fechar com trabalho ativo: espera tudo parar; passado isso, pergunta (nunca fecha sozinha)
        public const int CloseSliceMs = 250;          // ao fechar, de quanto em quanto a espera cancela o que entrou na fila
        public const int CloseListMax = 5;            // ao fechar, operações listadas na pergunta; o resto vira "e mais N"
        public const int CloseCheckFailuresMax = 5;   // ao fechar, falhas seguidas de conferir o que roda antes de deixar o dono decidir
        public const int EndSessionLogMs = 2000;      // o Windows encerrando a sessão: espera máxima para gravar o que ficou para trás
        public const int StallProbeMs = 50;           // vigia da meta M2 (só na versão de desenvolvimento)
        public const int StallLimitMs = 100;
        public const int StallSampleMs = 10;          // vigia: de quanto em quanto olha a etapa em curso enquanto espera a resposta
        public const int StageLogMs = 20;             // etapa da interface que leva isto ou mais vai para o registro (desenvolvimento)
        public const int StageRing = 512;             // últimas etapas guardadas para explicar uma travada
        public const long StackCaptureNoGcBytes = 16L << 20;   // captura da pilha da interface: região sem coleta (desenvolvimento)
        public const double IconStageKeepMs = 1;      // o ícone de uma linha só entra no anel se levou isto ou mais (desenvolvimento)
        public const int SortSyncMax = 20000;         // até isto o clique no cabeçalho ordena na hora; acima, fora da interface
        public const int RowEditMax = 64;             // releitura com até isto de linhas entrando e saindo: desloca as linhas (~0,5 ms cada) em vez de remarcar a seleção
    }
}
