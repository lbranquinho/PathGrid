# Metas da Fase 1: números medidos

**Onde foi medido.** Todos os números de velocidade deste documento (M1, M3, M4 e também M5) foram medidos em um só computador, de e para SSDs NVMe internos (`E:` e `D:`). Nada foi medido em pen drive, cartão de memória, disco USB externo, disco rígido mecânico, pasta de rede ou celular. As regras próprias desses aparelhos (um trabalho por vez no mesmo aparelho, sem leitura à frente) estão no código e passam nos testes automáticos, mas só com um aparelho simulado. Nenhum número daqui vale para esses aparelhos; o que falta medir em cada um está em "O que falta medir em cada tipo de aparelho".

Medido em 10/12/2026, neste computador, com o medidor `bin\PathGridBench.exe` (`bench\Bench.cs`), em duas etapas no ramo `fase-1`:

- **Primeira medição** (01:09), motor da versão `85e0414`: M3 não atingida (67%).
- **Segunda medição** (01:31 e 01:34), motor da versão `c332656`, com a leitura à frente descrita em "O que mudou no motor". É a que vale para o resumo.
- **Terceira execução** (01:44), só o conjunto grande, depois dos ajustes da revisão (o leitor continua falhando depois de uma falha; a fila solta a memória antes de se mostrar ociosa). Os ajustes não mudam o caminho de leitura cronometrado. Esta execução também confere o conteúdo: antes das rodadas, o PathGrid copia o conjunto uma vez com conferência ligada (relê cada arquivo gravado e compara o resumo), e o medidor falha se houver erro.

Todos os números saíram de execuções feitas nesse dia; nenhum foi estimado ou arredondado para cima. A saída completa de cada execução está guardada em `.superpowers\sdd\2026-12-09-pathgrid-fase1\`:

| Execução | Arquivo |
|---|---|
| 01:09 (`todos`, versão `85e0414`) | `task-15-bench-output-0109.txt` |
| 01:31 (`todos`, versão `c332656`) | `task-15-bench-output-0131.txt` |
| 01:34 (`grande`, versão `c332656`) | `task-15-bench-output-0134.txt` |
| 01:44 (`grande`, com os ajustes da revisão e a conferência do conteúdo) | `task-15-bench-output.txt` |

As tentativas de ajuste e os testes à parte descritos em "Tentativas de ajuste" e "O que mudou no motor" não têm saída guardada; os números estão como foram lidos na hora.

## Resumo

Todos os números de velocidade desta tabela (M1, M3, M4, M5) são de SSD NVMe interno, num só computador. Nenhum foi medido em pen drive, cartão, disco USB, disco mecânico, pasta de rede ou celular, e as regras desses aparelhos só foram testadas com aparelho simulado (ver "O que falta medir em cada tipo de aparelho").

| Meta | O que pede | Medido (M1 a M5: versão `c332656` e Tarefa 17; linhas da Tarefa 24: commit `213372b` mais as mudanças da Tarefa 24) | Resultado |
|---|---|---|---|
| M1 | Do comando ao primeiro byte gravado: menos de 1 s | 34,5 ms (mediana de 3, 10.000 arquivos pequenos) | **atingida** |
| M3 | Arquivos grandes: pelo menos 95% da velocidade do `robocopy /J` | 01:31: 1.227 MB/s contra 1.214 MB/s, **101%**; 01:34: 1.220 contra 1.270 MB/s, **96%**; 01:44: 1.151 contra 1.188 MB/s, **96%** | **atingida** nas três execuções (folga de 1 a 6 pontos) |
| M4 | 10.000 arquivos de 100 KB: tempo menor ou igual ao do Explorer; alvo 1,5 vez mais rápido | 1,58 s contra 14,00 s: **8,9 vezes mais rápido** | **atingida**, alvo de 1,5 vez também |
| M5 | Pasta com 100.000 itens: lista utilizável em menos de 1 s | lista da Tarefa 17 (commit `030d786`): primeira pintura com linhas em 92 ms, lista completa e ordenada em 209 ms (medianas de 3) | **atingida** (rolagem com o mouse não conferida por uma pessoa; ver abaixo) |
| M1, muitos selecionados | Do comando ao primeiro byte com 2.000 e 20.000 arquivos selecionados (Tarefa 24, `213372b` + Tarefa 24) | 2.000: 48 a 49 ms; 20.000: 72 a 82 ms (3 rodadas cada) | **atingida** (limite: ver "M1 com muitos itens selecionados") |
| M2 | A thread da interface nunca presa por mais de 100 ms | **Grupo C (10/12, 11:00 a 12:20, commits `662e6cd` a `75cbf07`):** abrir 100.000 + 100.000 itens, 20.000 + 20.000, 20 extensões novas, clique no cabeçalho com 100.000 itens (clique 0 ms) e copiar 20.000 itens à vista: só passa de 100 ms a abertura do programa (101 a 144 ms em todas as medições do grupo; na passada final, 102 a 124 ms em 8 de 15 rodadas; na rodada 1 da revisão, 101 a 120 ms em 6 de 15); releitura com 10.000 selecionados: entrega de 21 a 23 ms, nenhuma travada; com 99.999 ou 100.001 selecionados a lista entra em 21 a 41 ms, mas a linha de estado leva de 103 a 225 ms, e a entrega inteira de 126 a 266 ms (travadas de 102 a 256 ms); mover 20.000 arquivos: antes, travadas de 1.987 a 4.088 ms em 19 de 32 rodadas (causa achada: a interface criava a thread do pool); depois, nenhuma em 32 rodadas. Ainda passam de 100 ms: a abertura do programa, a releitura com cerca de 100.000 selecionados (a linha de estado), F5/F6 com 99.999 selecionados (ler a seleção, 101 a 103 ms), selecionar por padrão 10.000 linhas (342 a 399 ms) e o clique no cabeçalho com milhares de selecionados (490 a 523 ms ao instalar a nova ordem) (ver "M2, Grupo C"). Antes: tabelas em "M2" e "M2, depois da correção final" | **não atingida**, mais perto: as cópias, os moveres, a releitura e o clique no cabeçalho sem seleção grande (até cerca de 40.000 selecionados) não prendem mais; ficam os casos citados |
| M5 | (parte manual) rolar 100.000 linhas com o mouse | — | no roteiro manual (`TESTES-FASE1.md`, seção 4) |
| M6 | Janela visível em menos de 0,5 s, disco frio | só referência, a quente, Tarefa 24 (`213372b` + Tarefa 24): 1,40 a 1,57 s | fase 2 (ver "Tempo até a janela") |
| M7 | Memória: menos de 50 MB em repouso; menos de 100 MB com duas pastas de 100.000 itens | Repouso, Tarefa 24 (`213372b` + Tarefa 24): 38,8 MB privada (65,8 MB no conjunto de trabalho). Duas pastas de 100.000 itens, Grupo C (commit `5ac14a4`), 9 s depois de abrir, sem coleta forçada: **84,9 a 85,7 MB privada** (111,3 a 112,0 MB no conjunto de trabalho), 3 rodadas; antes da mudança, na mesma sessão: 143,4 a 147,4 MB (170,1 a 173,9 MB) | **em repouso atingida** pela memória privada; **com duas pastas de 100.000 atingida pela memória privada** (85 MB), **não atingida pelo conjunto de trabalho** (111 a 112 MB) |
| M8 | Em nenhuma falha simulada a origem é apagada sem destino completo e conferido | Tarefa 24 (`213372b` + Tarefa 24): 53 testes de mover, conflito e falha passam (lista em "M8") | **atingida nos casos simulados** |

Em arquivos grandes o PathGrid agora também passa o próprio Explorer: 3,34 s contra 3,73 s para os mesmos 4 GB (1,1 vez mais rápido). Na primeira medição tinha ficado atrás (4,65 s contra 3,63 s).

## O que falta medir em cada tipo de aparelho

As regras abaixo foram conferidas só com aparelho simulado, pelos testes `Job_Copy_SmallFilesExclusive_OneAtATime`, `Job_Copy_LargeFiles_OneAtATime_EvenWhenShared`, `Queue_TwoJobsSameExclusive_RunOneAfterAnother`, `Job_Copy_ReadAhead_FollowsSourceKind`, `Transfer_ReadAhead_AskedOnlyForTheSourceRead` e `Job_Copy_DeviceGoesOffline_WaitsThenResumes`. Antes de dizer qualquer coisa sobre velocidade num destes aparelhos, é preciso medir:

| Aparelho | Metas a medir | Casos do roteiro manual (`docs\TESTES-FASE1.md`) |
|---|---|---|
| Pen drive ou cartão de memória (USB 2 e USB 3) | M1 (primeiro byte), M3 (4 arquivos de 1 GB contra `robocopy /J`), M4 (10.000 arquivos de 100 KB contra o Explorer), M5 (abrir 100.000 itens), M2 durante a cópia | seção 10, casos 1 a 4 e 7 a 10; seção 9, caso 6 |
| Disco USB externo (HD ou SSD) | M1, M3, M4, M5, M2 durante a cópia | seção 10, casos 3 e 7; seção 12, caso 5 |
| Disco rígido mecânico interno | M1, M3, M4, M5 (pasta fora do cache do Windows), M2 durante a cópia | seção 12, caso 5 |
| Pasta de rede | M1, M3, M4, M5, M2 com o servidor lento ou fora do ar | seção 12, casos 4 e 6; seção 9, caso 6 |
| Celular (MTP) | a fase 1 não copia de ou para celular; só a M1 cita celulares e não foi medida | seção 6, caso 16 (a janela não trava) |

Só uma dessas medições foi feita, e pela metade (ver abaixo): o disco USB externo. As outras continuam sem aparelho.

### Disco USB externo (SSD em `G:`, 10/12)

4 arquivos de 1 GB, de `E:` (NVMe interno) para o SSD externo. Nas duas portas testadas o Windows negociou uma ligação **USB 2**, então o que limita é o cabo ou a porta, não o programa; a medição em USB 3 continua faltando.

| Porta | PathGrid | `robocopy /J` | Explorer |
|---|---|---|---|
| USB-C | 103,42 s (40 MB/s) | 103,66 s (40 MB/s) | 99,00 s (41 MB/s) |
| a porta usada antes | 38 MB/s | 38 MB/s | 39 MB/s |

- M3 (pelo menos 95% do `robocopy /J`): **atingida nesta ligação** (100%). O Explorer ficou uns 4% à frente; a 40 MB/s os três estão no teto do USB 2.
- M1 (primeiro byte): 39,7 ms.
- Conferir cópia: passou.
- Não medido neste disco: M4 (10.000 arquivos pequenos), M5, M2 durante a cópia e o cabo puxado no meio.

## O que mudou no motor (versão `c332656`)

A primeira medição mostrou que o gargalo era o jeito de ler a origem: um pedido de 1 MB de cada vez. Um teste à parte copiando 4 arquivos de 1 GB de `E:` para `D:` confirmou isso, sempre na mesma execução (mediana de 3): `robocopy /J` 1.459 MB/s, `CopyFileEx` sem cache chamado de dentro de um programa .NET 1.465 MB/s, a função de cópia do motor 951 MB/s, e um trabalho completo da fila 943 MB/s. O trabalho em volta da cópia custa cerca de 1%; o antivírus não favorece o `robocopy`. Lendo com 8 pedidos de 1 MB ao mesmo tempo, o mesmo teste chegou a 1.385 MB/s, igual ao `CopyFileEx` daquela execução (1.383 MB/s); reservar o espaço do destino antes não mudou nada.

Mudanças:

- **Leitura à frente.** Arquivo grande (a partir de 16 MB) vindo de SSD é lido com até 8 pedidos de 1 MB em andamento ao mesmo tempo, sempre na ordem do arquivo. Limite: **8 MB por arquivo copiado** (`Tuning.ReadAheadRequests` × `Tuning.Block`), devolvidos ao sistema quando o arquivo termina, é cancelado ou dá erro.
- **Só de SSD.** O trabalho já sabe o tipo do disco de origem. Disco mecânico, pendrive e celular (exclusivos) continuam com um pedido por vez, exatamente como antes. A releitura da conferência também continua um pedido por vez.
- **As garantias da cópia não mudaram.** Tudo ou nada; temporário e depois o nome final; o resumo (hash) é feito sobre os dados lidos e a conferência relê do disco; pausa e cancelamento entre blocos; cancelar não deixa temporário. Se o arquivo de origem crescer durante a leitura, é erro, nunca uma cópia cortada.
- **Memória devolvida.** Quando nenhum trabalho está rodando, a fila devolve ao sistema os blocos de cópia guardados. Antes eles ficavam guardados até o programa fechar. Memória privada do processo do medidor logo depois da cópia dos arquivos grandes: 32,5 MB às 01:09, 25,7 MB às 01:31 e 25,8 MB às 01:44.
- O tamanho do bloco continua 1 MB e o encadeamento continua com 8 blocos. Todos os testes automáticos passam (364).

## Como foi medido

- **Computador:** Intel Core i5-12600K (16 processadores lógicos), 32 GB de memória, Windows 11 Pro 10.0.26300.
- **Discos:** origem em `E:` (ADATA SX6000PNP, SSD NVMe, disco físico 2); destino em `D:` (Kingston SNV3S1000G, SSD NVMe, disco físico 1). São dois SSDs diferentes: a cópia vai de um disco para outro.
- **Antivírus:** Kaspersky ativo durante todas as medições (o Windows Defender estava em modo passivo). Ele examina os arquivos gravados por todos os concorrentes igualmente.
- **Comando:** `bin\PathGridBench.exe E:\teste\pg-bench\src D:\teste\pg-bench\dst todos`: às 01:09 (primeira medição, depois de conferir que `E:` tinha 162 GB livres e `D:` 294 GB) e às 01:31 (segunda medição). As execuções das 01:34 e 01:44 foram o mesmo comando com `grande` no lugar de `todos`. O medidor cria as pastas, recusa rodar com menos de 12 GB livres e apaga tudo no fim.
- **Conjuntos:** `grande` são 4 arquivos de 1 GB (4.294.967.296 bytes) com dados aleatórios; `pequenos` são 10.000 arquivos de 100 KB (1.024.000.000 bytes) em 100 pastas.
- **Rodadas:** cada concorrente copia cada conjunto 3 vezes, em ordem rotativa (quem foi primeiro numa rodada vai por último na seguinte). Antes de cada rodada a cópia anterior é apagada e o medidor espera 5 s. O resultado é a mediana das 3.
- **Conferência:** depois de cada rodada, o destino precisa ter os mesmos arquivos, com os mesmos tamanhos, que a origem; no PathGrid, o trabalho também precisa terminar sem erros nem conflitos. Nenhuma rodada falhou nessa conferência.
- **Concorrentes:**
  - PathGrid: o motor de cópia sem a janela (`CopyQueue.Enqueue` até a fila ficar ociosa).
  - `robocopy /E /J /NFL /NDL /NP` (só no conjunto grande, como pede a meta M3).
  - Explorer: o mesmo motor de cópia que o Explorer usa (`IFileOperation`, sem janela de progresso), copiando a pasta do conjunto.
- **MB/s:** 1 MB = 1.048.576 bytes.

### O que o cache do Windows muda

Os arquivos de origem tinham acabado de ser gravados, então o Windows ainda guardava parte deles na memória. Não é possível esvaziar esse cache sem privilégio de administrador.

- **Arquivos grandes:** o PathGrid e o `robocopy /J` leem e gravam **sem** o cache do Windows. Os dois leem do disco de verdade, então a comparação entre eles (a meta M3) é justa. Não sei se o Explorer lê pelo cache nesse caso; a linha dele serve só de referência.
- **Arquivos pequenos:** o PathGrid e o Explorer leem **pelo** cache e gravam pelo cache. As condições são iguais para os dois, então a comparação (a meta M4) é justa. Nos dois casos o tempo termina quando a cópia acaba, e parte do que foi gravado ainda pode estar a caminho do disco.
- O Explorer foi medido sem a janela de progresso. Copiando pela janela normal ele pode levar um pouco mais.

## M1: o primeiro byte

Tempo entre colocar a cópia na fila e o primeiro byte gravado.

| Execução (saída guardada) | Conjunto | Rodada 1 | Rodada 2 | Rodada 3 | Mediana |
|---|---|---|---|---|---|
| 01:31 (`…-0131.txt`) | pequenos (é o que vale para a meta) | 34,2 ms | 34,5 ms | 47,6 ms | **34,5 ms** |
| 01:31 (`…-0131.txt`) | grande | 142,7 ms | 13,0 ms | 38,9 ms | 38,9 ms |
| 01:34 (`…-0134.txt`) | grande | 129,2 ms | 23,1 ms | 11,3 ms | 23,1 ms |
| 01:44 (`task-15-bench-output.txt`) | grande | 13,1 ms | 15,9 ms | 15,8 ms | 15,8 ms |
| 01:09 (`…-0109.txt`, versão `85e0414`) | pequenos | 37,0 ms | 48,2 ms | 33,5 ms | 37,0 ms |
| 01:09 (`…-0109.txt`, versão `85e0414`) | grande | 141,8 ms | 24,7 ms | 21,0 ms | 24,7 ms |

Sem piora com a leitura à frente. A primeira cópia do programa leva cerca de 140 ms (o programa ainda está carregando o próprio código e consultando os discos pela primeira vez); as seguintes, de 10 a 50 ms. Às 01:44 a primeira rodada cronometrada já não foi a primeira cópia do programa (a conferência do conteúdo veio antes), por isso não aparece o tempo de cerca de 140 ms. O pior caso, 142,7 ms, também fica bem abaixo de 1 s.

Não medido: a parte da M1 sobre celulares (não havia celular ligado a este computador).

## M3: arquivos grandes (4 arquivos de 1 GB, `E:` → `D:`)

### Segunda medição (versão `c332656`, com leitura à frente)

Execução `todos`, 01:31:

| Concorrente | Rodada 1 | Rodada 2 | Rodada 3 | Mediana | Velocidade |
|---|---|---|---|---|---|
| PathGrid | 3,52 s | 3,34 s | 3,34 s | 3,34 s | **1.227 MB/s** |
| `robocopy /J` | 3,22 s | 3,37 s | 3,63 s | 3,37 s | **1.214 MB/s** |
| Explorer | 3,73 s | 3,68 s | 3,77 s | 3,73 s | 1.098 MB/s |

1.227 ÷ 1.214 = **101%** do `robocopy /J`: **atingida**.

Como o `robocopy` variou bastante nessa execução (3,22 a 3,63 s), repeti só o conjunto grande (`grande`, 01:34):

| Concorrente | Rodada 1 | Rodada 2 | Rodada 3 | Mediana | Velocidade |
|---|---|---|---|---|---|
| PathGrid | 3,48 s | 3,30 s | 3,36 s | 3,36 s | **1.220 MB/s** |
| `robocopy /J` | 3,23 s | 3,39 s | 3,22 s | 3,23 s | **1.270 MB/s** |
| Explorer | 3,79 s | 3,69 s | 3,75 s | 3,75 s | 1.092 MB/s |

1.220 ÷ 1.270 = **96%**: **atingida**, com folga pequena (1 ponto).

Terceira execução (`grande`, 01:44, com os ajustes da revisão; saída em `task-15-bench-output.txt`). Antes das rodadas, a conferência do conteúdo com o PathGrid (conferência ligada) terminou sem erros, em 5,50 s.

| Concorrente | Rodada 1 | Rodada 2 | Rodada 3 | Mediana | Velocidade |
|---|---|---|---|---|---|
| PathGrid | 3,32 s | 3,57 s | 3,56 s | 3,56 s | **1.151 MB/s** |
| `robocopy /J` | 3,45 s | 3,58 s | 3,43 s | 3,45 s | **1.188 MB/s** |
| Explorer | 4,11 s | 3,99 s | 4,06 s | 4,06 s | 1.008 MB/s |

1.151 ÷ 1.188 = **96%** (96,9%): **atingida**. Nessa execução os três concorrentes ficaram mais lentos que às 01:31 e 01:34.

As três execuções ficaram em 101%, 96% e 96%. O que mais mexe na porcentagem é a variação dos próprios discos e do `robocopy` entre execuções. Com uma folga de 1 ponto em uma delas, não dá para afirmar que fica acima de 95% em toda execução neste computador.

### Primeira medição (versão `85e0414`, um pedido de leitura por vez)

| Concorrente | Rodada 1 | Rodada 2 | Rodada 3 | Mediana | Velocidade |
|---|---|---|---|---|---|
| PathGrid | 4,76 s | 4,65 s | 4,60 s | 4,65 s | **881 MB/s** |
| `robocopy /J` | 3,12 s | 3,25 s | 3,10 s | 3,12 s | **1.314 MB/s** |
| Explorer | 3,63 s | 3,60 s | 3,70 s | 3,63 s | 1.128 MB/s |

881 ÷ 1.314 = **67%** do `robocopy /J`. A meta pede 95% (1.248 MB/s, ou no máximo 3,28 s): não atingida naquela versão.

Não medido: cópia de ou para pendrive, disco externo USB ou disco mecânico (nenhum estava ligado a este computador). Só o par de SSDs acima foi medido. Nesses discos a leitura continua como na primeira medição (um pedido por vez), então não deveriam piorar, mas isso não foi medido.

### Tentativas de ajuste (primeira medição)

A tarefa permitia mudar só as constantes de `src\Core\Tuning.cs`, em até 5 tentativas. Cada tentativa é uma execução de `bin\PathGridBench.exe E:\teste\pg-bench\src D:\teste\pg-bench\dst grande` (3 rodadas por concorrente, mediana), feita na mesma noite. O `robocopy` varia de uma execução para outra, por isso a porcentagem compara sempre com o `robocopy` da mesma execução.

| Tentativa | Bloco | Blocos no encadeamento | PathGrid (3 rodadas) | `robocopy /J` (3 rodadas) | Medianas | % do robocopy |
|---|---|---|---|---|---|---|
| original | 1 MB | 8 | 4,97 / 4,60 / 4,57 s | 3,12 / 3,27 / 3,10 s | 890 contra 1.312 MB/s | 68% |
| 1 | 4 MB | 8 | 4,60 / 4,48 / 4,49 s | 3,33 / 3,45 / 3,34 s | 912 contra 1.227 MB/s | 74% |
| 2 | 16 MB | 8 | 4,03 / 3,93 / 3,75 s | 3,40 / 3,43 / 3,29 s | 1.043 contra 1.204 MB/s | 87% |
| 3 | 16 MB | 2 | 4,07 / 4,13 / 4,11 s | 3,45 / 3,77 / 3,59 s | 997 contra 1.141 MB/s | 87% |
| 4 | 16 MB | 4 | 4,07 / 3,68 / 3,68 s | 3,22 / 3,36 / 3,22 s | 1.112 contra 1.273 MB/s | 87% |
| 5 | 8 MB | 4 | 4,19 / 3,82 / 3,76 s | 3,42 / 3,28 / 3,13 s | 1.072 contra 1.247 MB/s | 86% |

A linha "original" é a primeira execução completa (`todos`, às 00:48), com os valores que já estavam no programa. A medição final do resumo (01:09), com esses mesmos valores, deu 67%.

**Nenhum ajuste chegou a 95%.** O melhor foi 87%, com blocos de 16 MB. E esse ajuste tem dois custos, por isso **o programa ficou com os valores originais** (1 MB e 8 blocos), e os números do resumo são desses valores:

1. Com blocos de 8 ou 16 MB, 4 testes automáticos do motor falham (`Transfer_SmallFile_RunsOnCallerThread`, `Transfer_LargeFile_WriteFails_StopsReaderAndCleans`, `Transfer_LargeFile_Cancel_StopsReaderAndCleans`, `Transfer_RealDisk_Cancel_LeavesFolderEmpty`: 349 passam, 4 falham). Esses testes partem do princípio de que um arquivo "grande" (a partir de 16 MB) tem muitos blocos; com blocos de 16 MB ele tem um só. A regra desta tarefa exige que todos os testes passem com o ajuste escolhido.
2. Na versão `85e0414`, os blocos de cópia ficavam guardados na memória depois da cópia, para a próxima (desde `c332656` a fila os devolve quando fica ociosa). Medido no processo do medidor logo depois de copiar os arquivos grandes: memória privada de 32,5 MB com blocos de 1 MB, e de 49,6 MB com blocos de 8 MB (tentativa 5). Com 16 MB seria mais (não medi). Isso pesa contra a meta M7 (menos de 50 MB em repouso).

### O que faltava para a meta (análise da primeira medição)

O motor foi mudado depois desta análise (ver "O que mudou no motor").

Medi separadamente o que cada disco consegue fazer, com pequenos programas de teste fora do motor (numa pasta temporária, entre 00:55 e 01:05), sempre sem o cache do Windows, 3 vezes cada, com 2 a 3 s de pausa entre elas (mediana):

Leitura de um arquivo de 4 GB em `E:` (o disco de origem):

| Como lê | Velocidade |
|---|---|
| Blocos de 1 MB, um de cada vez (como o motor faz hoje) | 915 MB/s |
| Blocos de 16 MB, um de cada vez | 1.288 MB/s |
| Blocos de 1 MB, 8 pedidos ao mesmo tempo | 1.274 MB/s |
| Blocos de 4 MB, 4 pedidos ao mesmo tempo | 1.262 MB/s |

Gravação de 1 GB em `D:` (o disco de destino), blocos de 1 MB, um de cada vez: 3.079 MB/s.

O que isso mostra:

- **O gargalo é a leitura do disco de origem.** Lendo um bloco de 1 MB de cada vez, o disco `E:` não passa de 915 MB/s, e é praticamente isso que o PathGrid alcança (881 MB/s). O `robocopy` chega a 1.314 MB/s; não medi como ele lê, mas os testes acima mostram que o disco só passa de 915 MB/s quando recebe pedidos maiores ou vários ao mesmo tempo. O disco de destino não limita: grava três vezes mais rápido do que isso.
- Pedidos maiores (16 MB) ou vários pedidos ao mesmo tempo levam a leitura a cerca de 1.270 a 1.290 MB/s, perto do que o `robocopy` consegue.
- Para chegar à meta é preciso **mudar o motor**, não só os números: o leitor de arquivos grandes precisa pedir mais dados por vez (vários pedidos ao mesmo tempo, ou blocos maiores só para arquivos grandes, separados dos blocos usados nos arquivos pequenos, para não aumentar a memória nem mexer na cópia de arquivos pequenos). Os testes que dependem do tamanho do bloco teriam de ser revistos junto.
- Mesmo com blocos de 16 MB, ainda faltavam cerca de 8 pontos (87% contra 95%). A investigação seguinte (em "O que mudou no motor") mediu, na mesma execução, a função de cópia do motor e um trabalho completo da fila: a diferença entre os dois é de cerca de 1%. **Conclusão: toda a diferença estava no jeito de ler a origem (o tamanho e a quantidade de pedidos de leitura), não no caminho do trabalho.** Com 8 pedidos de 1 MB ao mesmo tempo o motor alcança o `robocopy`.

## M4: 10.000 arquivos de 100 KB (`E:` → `D:`)

Segunda medição (versão `c332656`, 01:31):

| Concorrente | Rodada 1 | Rodada 2 | Rodada 3 | Mediana | Velocidade |
|---|---|---|---|---|---|
| PathGrid | 1,99 s | 1,57 s | 1,58 s | **1,58 s** | 618 MB/s |
| Explorer | 14,00 s | 14,32 s | 13,26 s | **14,00 s** | 70 MB/s |

14,00 ÷ 1,58 = **8,9 vezes mais rápido** que o Explorer. A meta pedia no mínimo o mesmo tempo, e como alvo 1,5 vez mais rápido: **atingida**, com folga. Arquivos de 100 KB não usam a leitura à frente; não houve piora.

Primeira medição (versão `85e0414`): PathGrid 1,97 / 1,66 / 1,61 s (mediana 1,66 s, 587 MB/s), Explorer 14,04 / 14,35 / 13,62 s (mediana 14,04 s): 8,5 vezes mais rápido.

Com o antivírus examinando cada arquivo novo, o Explorer pode ser mais afetado que o PathGrid; não medi sem o antivírus.

## M5: pasta com 100.000 itens

Medido em 10/12/2026 às 02:10, na Tarefa 17, com a versão de desenvolvimento (`bin\PathGridDev.exe`, lista virtual `FileList` sobre o `ListView`) ligada provisoriamente ao painel esquerdo. O código medido é o do commit `030d786`; a única diferença entre o executável medido e esse commit é a largura da coluna "Data de modificação" (`S(140)` no medido, `S(165)` no commit), fora do caminho cronometrado.

- **Pasta:** `bin\pg-100k` dentro do projeto, em `E:` (ADATA SX6000PNP, SSD NVMe), com 100.000 arquivos vazios (`arquivo-000001.txt` … `arquivo-100000.txt`, alternando as extensões `.txt`, `.jpg`, `.pdf` e `.docx`), criados logo antes (em 5 s) e apagados no fim. Como tinham acabado de ser criados, o Windows ainda guardava a pasta na memória: a listagem não leu o disco de verdade. Não é possível esvaziar esse cache sem privilégio de administrador.
- **Comando:** `bin\PathGridDev.exe /left=bin\pg-100k /do=m5`, três vezes, cada uma num processo novo (então cada rodada inclui a primeira compilação do código da lista pelo .NET). Kaspersky ativo.
- **Janela:** 80% da área de trabalho (2048×1113), o painel esquerdo com cerca de 1.000 px de largura e umas 32 linhas visíveis.
- **Como o tempo é contado:** um `Stopwatch` começa quando a listagem é pedida (a janela já está na tela). A listagem roda numa thread e entrega blocos de 512 itens; a interface recebe o primeiro bloco na hora e os seguintes no máximo a cada 100 ms, e a cada entrega ordena a visão inteira (`ListModel.Apply`), atualiza a lista (`Reload`) e pinta. "Primeira pintura" para no fim da primeira pintura com linhas; "lista completa" para no fim da pintura depois do último bloco, já com os 100.000 itens ordenados por nome.
- **Depois da lista completa**, na mesma rodada: rolar até o último item (`EnsureVisible` e pintura), ordenar por data como faz o primeiro clique no cabeçalho "Data de modificação" (ordem decrescente, `Apply`, `Reload` e pintura; o clique em si não foi simulado), `Reload` com 1 item selecionado, selecionar tudo e `Reload` com tudo selecionado.

| Rodada | Primeira pintura | Lista completa ordenada | Rolar ao fim | Ordenar por data: total (dentro dele, o `Apply`) | `Reload`, 1 selecionado | Selecionar tudo | `Reload`, tudo selecionado |
|---|---|---|---|---|---|---|---|
| 1 | 108 ms | 222 ms | 11 ms | 46 ms (28 ms) | 9 ms | 13 ms | 4 ms |
| 2 | 88 ms | 206 ms | 10 ms | 43 ms (27 ms) | 7 ms | 12 ms | 4 ms |
| 3 | 92 ms | 209 ms | 15 ms | 43 ms (28 ms) | 7 ms | 12 ms | 4 ms |
| **Mediana** | **92 ms** | **209 ms** | 11 ms | 43 ms (28 ms) | 7 ms | 12 ms | 4 ms |

**Atingida:** a lista mostra linhas em menos de 0,11 s e está completa e ordenada em menos de 0,23 s, contra o limite de 1 s. Nas três rodadas a seleção de 1 item continuou selecionada depois do `Reload`, e com tudo selecionado a lista devolveu os 100.000 itens.

Nada ficou lento nessas operações. O que não foi medido: rolar com o mouse ou arrastando a barra (só a rolagem pelo programa até o fim foi cronometrada; a fluidez da rolagem à mão precisa de alguém na tela) e uma pasta que o Windows ainda não tenha na memória (disco frio).

## Medições da Tarefa 24 (programa completo, com janela)

### Condições

- **Quando:** 10/12/2026, entre 06:23 e 06:40.
- **Versão:** a árvore de trabalho do ramo `fase-1` sobre o commit `213372b`, com as mudanças da Tarefa 24 (favoritos), que são o commit `docs: roteiro de teste, metas medidas e README da fase 1`. Nenhuma mudança da Tarefa 24 está no caminho de listagem ou de cópia.
- **Executável:** a versão de desenvolvimento, `bin\PathGridDev.exe` (`build.cmd dev`), dirigida pelo condutor de teste (`/left=`, `/right=`, `/select=*`, `/do=copy`, `/do=m5`, `/exit`). É a versão que tem o vigia da M2; ela também guarda as configurações em `bin\dev-settings`, longe das do usuário.
- **Computador, discos e antivírus:** os mesmos de "Como foi medido" acima (i5-12600K, 32 GB, Windows 11 Pro 10.0.26300, Kaspersky ativo). Todos os dados ficaram em `E:` (ADATA SX6000PNP), em `bin\m` dentro do projeto, origem e destino no mesmo disco; criados logo antes (47,5 s para tudo) e apagados no fim.
- **Cache:** a quente. Os arquivos tinham acabado de ser criados e o executável tinha acabado de rodar; não é possível esvaziar o cache do Windows sem privilégio de administrador.
- **Dados:** 10.000 arquivos de 100 KB em 100 pastas; 2.000 e 20.000 arquivos de 1 KB, cada conjunto numa pasta só (mais uma pasta de 20.000 arquivos de 1 KB com conteúdo aleatório); duas pastas de 100.000 arquivos vazios (extensões `.txt`, `.jpg`, `.pdf` e `.docx` alternadas).
- **Janela:** o tamanho que o programa escolhe na primeira abertura (80% da área de trabalho).

### M1 com muitos itens selecionados

Tempo do comando de cópia (`/do=copy`, com todos os arquivos da pasta selecionados) até o primeiro byte gravado, como a linha `início:` do condutor mostra. Cada rodada é um processo novo e começa com o destino vazio.

| Seleção | Rodada 1 | Rodada 2 | Rodada 3 | Outras |
|---|---|---|---|---|
| 2.000 arquivos de 1 KB | 48 ms | 49 ms | 48 ms | |
| 20.000 arquivos de 1 KB | 72 ms | 82 ms | 82 ms | 74 e 75 ms (destinos novos), 86 ms (conteúdo aleatório) |
| 100 pastas com 10.000 arquivos de 100 KB | 51 ms | 60 ms | 51 ms | |

**Atingida**, longe de 1 s. Na Tarefa 22 a correção tinha medido 46 a 57 ms e 81 a 85 ms; antes dela, 2,9 a 4,1 s e cerca de 26 s. **Limite conhecido:** o custo do início ainda cresce com o número de pastas de origem diferentes entre os itens selecionados (cerca de 0,3 ms por pasta). Uma seleção de muitos itens numa pasta só, como a medida aqui, não sofre com isso.

### M2: a thread da interface

O vigia da versão de desenvolvimento (`MainForm.StallWatch`) posta uma mensagem na thread da interface a cada 50 ms e grava `ui-stall | N ms` no registro (`bin\dev-settings\logs\pathgrid.log`) quando a resposta demora mais de 100 ms. Ele mede a espera da mensagem: duas tarefas da interface seguidas somam. Conferência do vigia: `/do=travar:350` (prende a interface 350 ms de propósito) gravou `ui-stall | 436 ms`.

| O que rodou | Rodadas | Linhas `ui-stall` |
|---|---|---|
| Cópia de 10.000 arquivos de 100 KB (100 pastas), painel direito no destino | 3 | **nenhuma** |
| Cópia de 2.000 arquivos de 1 KB | 3 | nenhuma |
| Abrir a pasta de 100.000 itens (sem outra ação) | 3 | uma por abertura: 243, 241 e 226 ms |
| Abrir a pasta de 100.000 itens com `/do=m5` | 3 | uma por rodada: 423, 430 e 421 ms |
| Abrir uma pasta pequena (só a abertura do programa) | 2 | uma por abertura: 102 e 102 ms |
| Abrir a pasta de 20.000 itens; e com `/select=*` | 1 + 1 | 121 ms; 131 ms |
| Cópia de 20.000 arquivos de 1 KB, origem com 20.000 itens à vista | 6 | uma por rodada, logo no início: 106, 106, 104, 109 e 103 ms; na primeira rodada, também 1.228 e 4.493 ms |

De onde vêm, medido com cronômetros provisórios na entrega da listagem (tirados depois):

- **Abrir uma pasta grande.** A listagem roda fora da interface, mas a última entrega é aplicada de uma vez na thread da interface: com 100.000 itens, juntar os 99.488 restantes ao modelo levou 56 ms e ordenar a visão inteira (`ListModel.Apply`) 45 ms; a entrega inteira, 108 ms. Somada às entregas anteriores que já estavam na fila de mensagens, dá os 226 a 243 ms. Com `/do=m5` a medição faz, em seguida e de uma vez, rolar ao fim, ordenar por data e selecionar tudo, por isso 420 ms.
- **Os cerca de 105 ms com 20.000 itens** que a Tarefa 22 viu durante uma cópia são os mesmos daqui: aparecem uma vez, no início, quando o painel recebe a listagem da pasta de origem (primeiro bloco com ícones, cerca de 50 ms, mais a entrega final, cerca de 24 ms, e a pintura). Não vêm da cópia: durante as cópias, as releituras do painel de destino (cada uma de 22 a 50 ms com até 20.000 itens) não passaram de 100 ms.
- **A abertura do programa** com uma pasta pequena fica no limite (102 ms): a primeira entrega de cada painel (ícones e primeira pintura, até 71 ms) chega logo depois de a janela aparecer.
- **1.228 e 4.493 ms** apareceram uma vez só, na primeira cópia de 20.000 arquivos. Nessa rodada a cópia inteira foi lenta (18 s, contra 4 a 5 s nas outras), então o computador todo estava ocupado; a causa na interface não foi encontrada. Não se repetiu em 5 cópias seguintes de 20.000 arquivos, nem numa de 20.000 arquivos de conteúdo aleatório que levou 41 s.

**Não atingida.** As cópias em si não prendem a interface. O que prende é aplicar e ordenar de uma vez a listagem de uma pasta grande (cerca de 0,1 s com 20.000 itens e 0,2 s com 100.000), além da ocorrência isolada de 4,5 s, que fica sem explicação.

### M2, depois da correção final (ordenar fora da interface)

A listagem agora monta as chaves e ordena cada bloco na thread que lista (`ListModel.Prepare`); a interface só intercala o bloco já ordenado na lista (`ListModel.Merge`/`Replace`, linear) e filtra. Medido em 10/12/2026, 07:20 a 07:33, mesmo computador, dados em `bin\fx` (apagados no fim), `bin\before\PathGridDev.exe` = o commit `6637dea` sem a correção, `bin\PathGridDev.exe` = com ela, alternados na mesma sessão.

| O que rodou | Rodadas | Antes | Depois |
|---|---|---|---|
| Abrir 100.000 itens (`.txt .jpg .pdf .docx`), pasta pequena no outro painel | 3 | 195, 200, 192 ms | **nenhuma** |
| Abrir 20.000 itens, pasta pequena no outro painel | 2 | 110, 106 ms | **nenhuma** |
| Navegar (Enter) para 100.000 itens com o programa já aberto | 2 | 108, 295 ms | **nenhuma** |
| Navegar para 100.000 itens e digitar o filtro "arquivo 5" no meio da listagem | 1 | 115 e 533 ms | **nenhuma** (mesmo resultado: 10.752 itens) |
| Abrir 100.000 e 20.000 itens com 20 extensões desconhecidas (`.ext0` a `.ext19`) | 4 | 333, 371, 367, 302 ms | 161, 190, 175, 141 ms |
| Cópia de 20.000 itens (19.600 arquivos e 400 pastas), origem e destino à vista | 1 | 139 ms (início) | 119 ms (início); 16 releituras do destino de 1 a 21 ms |
| Releitura automática de 100.000 itens com 1.100 selecionados | 1 | — | nenhuma (entrega de 55 ms) |
| idem com 10.877 selecionados | 2 | nenhuma, mas a seleção se perdia (acima de 1.000) | 342 e 328 ms; a seleção fica |
| idem com cerca de 98.000 selecionados | 1 | a seleção se perdia | entrega de 206 ms; a seleção fica |
| Clique no cabeçalho com 100.000 itens (ordenação inteira, ainda na thread da interface): Nome, Tamanho, Data de modificação, Tipo | 1 cada | 124, 36, 55, 84 ms | 136, 30, 43, 84 ms (com filtro: 161 ms) |
| Mover (F6) 20.000 arquivos selecionados, mesmo volume, depois da correção do "mesmo volume?" por pasta (`b53ab15`) | 19 | — | em 17, nenhuma; em 2, uma travada no início do mover: 4.492 ms e 933 ms, **causa não encontrada** |

Para onde vai o tempo que ainda passa de 100 ms (cronômetros provisórios, tirados depois):

- **Primeira pintura de uma pasta com muitas extensões novas.** O tempo está todo no `EndUpdate` da primeira entrega (512 itens): 80 a 116 ms, com o modelo levando 0 ms. A pintura pede ao Windows o ícone de cada extensão ainda não vista (`Icons.ByExtension`, `SHGetFileInfo` com `SHGFI_USEFILEATTRIBUTES`, na thread da interface; guardado depois). Com 20 extensões novas de uma vez passa de 100 ms; com as 4 comuns, não. Não mudei: é o desenho do cache de ícones, fora desta correção.
- **Releitura com milhares de itens selecionados.** Manter a seleção custa uma mensagem `LVM_SETITEMSTATE` por linha marcada, cerca de 34 µs cada dentro do controle (não é o WinForms: engolir os avisos `LVN_ITEMCHANGING/CHANGED` não mudou nada). A lista marca o lado menor (acima da metade, seleciona tudo e desmarca o resto), então o custo cresce com o lado menor. Até uns 2.500 itens marcados fica abaixo de 100 ms; com 98.000 de 100.000 marcados a entrega mediu 206 ms.
- **Clique no cabeçalho de uma pasta muito grande.** A ordenação inteira pedida pelo clique continua na thread da interface: 136 ms por Nome com 100.000 itens (161 ms com filtro). Não foi mudado nesta correção.
- **Início de um mover com 20.000 linhas selecionadas.** Duas travadas (4.492 e 933 ms) em 19 rodadas, sem causa encontrada; as releituras da lista medidas nessas rodadas levaram de 1 a 28 ms, então não vêm delas. Fica para investigar na fase 2 (medir cada etapa da thread da interface no início do F6).

A entrega de uma pasta inteira (o modelo mais `FileList.Reload`) agora leva 3 a 10 ms com 100.000 itens; o intervalo do vigia da pasta passou a contar a listagem mais o tempo dessas entregas.

### M2, Grupo C (medir cada etapa e tirar as travadas)

Medido em 10/12/2026, 11:00 a 12:20, mesmo computador, dados em `bin\fx` (apagados no fim), versão de desenvolvimento. O vigia agora diz em que etapa a interface estava (`UiTrace`: etapas terminadas com o tempo, amostras da etapa em curso a cada 10 ms, coletas de lixo no meio) e, se ela fica presa 1 s, grava a pilha nativa da thread da interface.

| Caso | Rodadas | Antes | Depois |
|---|---|---|---|
| Primeira pintura com 20 extensões novas (`ext20` + 20.000 itens) | 3 / 5 | 138, 136, 142 ms | nenhuma travada dos ícones (o ícone de extensão nova vem da thread de ícones; a lista mostra o genérico e repinta); só a da abertura do programa, 101 ms em 1 de 5 |
| Clique no cabeçalho, 100.000 itens (ordem feita fora da interface acima de 20.000 itens) | 2 a 3 por coluna, antes e depois | Nome 49 a 55 ms, Tamanho 43 a 51 ms, Tipo 80 a 82 ms, Tipo → Nome 112 e 119 ms | clique 0 a 1 ms (também nos 9 cliques da passada final); instalar a ordem pronta 4,6 a 7,9 ms |
| Releitura automática de 100.000 itens com 10.000 selecionados | 3 | entrega de 374 ms | entrega de 21 a 33 ms; a seleção fica (conferida item a item) |
| idem com 40.952 selecionados | 3 | — | entrega de 64,6 a 68,7 ms |
| idem com 99.999 ou 100.001 selecionados | 3 + 3, mais 3 + 3 na rodada 1 | entrega de 235 ms | a lista entra em 21 a 41 ms; com a linha de estado, a entrega inteira leva 126 a 266 ms (linha de estado 103 a 225 ms; travadas de 102 a 256 ms). **Não atingida** |
| Mover (F6) 20.000 arquivos selecionados, os dois painéis com 20.000 itens | 32 + 32 | em 19 de 32, uma travada de 1.987 a 4.088 ms; em 3, a pintura da lista levou 636 a 647 ms | **nenhuma** travada durante ou depois do mover (32 rodadas, 20.000 movidos em todas) |
| Abrir 100.000 + 100.000, 20.000 + 20.000, cópia de 20.000 à vista (passada final) | 3 cada | — | só a abertura do programa: 105 a 124 ms em 5 de 9 rodadas; nas cópias, releituras do destino de 3 a 21 ms |

Causas e mudanças:

- **Mover de 20.000 arquivos.** A travada estava na releitura pedida pelo vigia da pasta (`Pane.Load`), na linha do `Task.Run`. A pilha nativa tirada com 1 s de travada (3 de 3 vezes) mostrou a interface dentro de `CreateThread`: no .NET Framework quem enfileira no pool cria a thread que falta, e com a movida em andamento criar uma thread chegou a levar segundos. Agora o `Task.Run` é feito por uma thread própria (`Starter`); a interface só enfileira. As 3 pinturas de cerca de 640 ms e uma entrega de 820 ms vista uma vez antes da correção não voltaram nas 32 rodadas de depois; a causa delas não foi isolada.
- **Releitura com muitos selecionados.** Quando a lista nova é a anterior com até 64 itens a mais ou a menos na mesma ordem, a lista insere e apaga só essas linhas no controle, que leva a seleção junto; antes, remarcava linha por linha (cerca de 34 µs cada dentro do controle). Fica: a linha de estado com cerca de 100.000 selecionados (e não todos) lê a seleção do controle uma linha por vez (`LVM_GETNEXTITEM`, cerca de 1 µs por item) para somar os tamanhos: 103 a 225 ms, então a releitura com 99.999 ou 100.001 selecionados ainda passa de 100 ms. Com tudo selecionado a contagem vem de uma mensagem só. Não corrigido: tirar isso pede a lista guardar a própria seleção (avisos `LVN_ITEMCHANGED`/`LVN_ODSTATECHANGED`), uma mudança maior.
- **Ainda passam de 100 ms:** a abertura do programa (primeira pintura e compilação do código, 101 a 144 ms em todas as medições do grupo); a releitura com 99.999 ou 100.001 selecionados (a linha de estado, acima); F5/F6 com 99.999 selecionados (ler a seleção do controle, 101 a 103 ms; montar os caminhos, 9 a 14 ms); selecionar por padrão 10.000 linhas (342 a 399 ms, uma marcação por linha); trocar a ordem com 14.670 selecionados (490 a 523 ms ao instalar a ordem pronta, mesma marcação).

Correções da revisão, rodada 1 (10/12, 12:45 a 13:30, mesmo computador e método):

- **A interface não cria thread nem enfileira no pool.** Além do `Task.Run` do vigia (`Pane.Load`), passaram pelo lançador as gravações de configuração, os três `Task.Run` do `MainForm` (registros do fechamento), o início das threads STA do shell e da área de transferência e o fim de trabalho que chega pela interface. Os lançamentos de um `Starter` são em fila: um lançamento lento atrasa os seguintes do mesmo lançador, e a janela continua respondendo. Mover 20.000 arquivos, 32 rodadas de novo: 20.000 movidos em todas, **nenhuma travada durante ou depois do mover**; a travada da abertura (com os 20.000 selecionados na abertura) apareceu em 31 de 32 rodadas, 109 a 135 ms (antes, 19 de 32, 111 a 144 ms; num teste à parte de 10 aberturas com os mesmos 20.000 selecionados, 1 de 10, 101 ms). A diferença entre as 31 e as 19 não foi investigada.
- **Ordenar durante a listagem** espera o fim dela: com 100.000 itens chegando, a entrega final reordenava tudo na interface (58 a 63 ms); agora nenhuma etapa da entrega passa de 50 ms.
- **Achar um caminho na lista** (renomear, caixa de edição): 14 a 16 ms com 100.000 itens; agora 1 a 2 ms.
- **A etapa "cadeado da fila"** (`BlockPool.Trim` dentro do cadeado da `CopyQueue`) nunca apareceu numa travada nem passou de 20 ms no registro de desenvolvimento de 10/12 desde as 7:55 (10.035 linhas, 207 travadas registradas, inclusive as de 2 a 4 s do mover antes da correção; nenhuma com ela).
- Passada final repetida: abertura 101 a 120 ms em 6 de 15; clique no cabeçalho 0 a 1 ms; cópia de 20.000 à vista, primeiro byte 71 a 78 ms, releituras do destino de 2 a 13 ms.

### M2, marcar milhares de linhas (10/12, à tarde)

Pasta com 20.000 arquivos vazios, 10.000 deles `*.txt`; versão de desenvolvimento, 2 rodadas cada.

| Caso | Antes | Depois |
|---|---|---|
| Selecionar por padrão 10.000 linhas | 354 ms | 274 a 279 ms |
| Clique no cabeçalho com 10.000 selecionados | 348 a 367 ms | 273 a 298 ms |
| Selecionar por padrão quando casa a lista inteira (20.000) | — | 11 ms |

- **Causa achada:** cada linha que muda de estado custa cerca de 26 µs dentro do controle de lista do Windows, e esse tempo é o aviso de acessibilidade (`NotifyWinEvent`) que o controle manda quando algum programa da máquina pede esses avisos; nesta máquina havia quem pedisse (`IsWinEventHookInstalled` deu verdadeiro para os cinco eventos conferidos). Ler o estado de uma linha, ou marcar uma que já está marcada, custa 1 µs. Não foi medido numa máquina sem ninguém pedindo avisos.
- **O que mudou:** o painel deixou de tratar o aviso de cada linha (34 para 26 µs por linha) e a seleção por padrão passou a marcar o lado menor (tudo numa mensagem, depois desmarca o que não casa).
- **Continua acima de 100 ms** a partir de umas 3.800 linhas mudando de estado de uma vez. Tirar isso pede outra coisa: marcar em fatias entre mensagens (com os comandos esperando a seleção ficar pronta) ou o programa guardar a seleção por conta própria. Nenhuma das duas foi feita.

### Tempo até a janela (referência; a meta M6 é da fase 2)

Do `Start-Process` até a janela principal existir e estar visível (`IsWindowVisible`, consultado a cada 5 ms), com uma pasta pequena num painel e "Este Computador" no outro. A quente: o executável tinha rodado dezenas de vezes nos minutos anteriores. Inclui a partida do .NET e a compilação do código do programa (o executável não é pré-compilado).

| Rodada | 1 | 2 | 3 | 4 |
|---|---|---|---|---|
| Tempo | 1.567 ms | 1.411 ms | 1.401 ms | 1.396 ms |

A M6 pede menos de 0,5 s com disco frio: hoje, mesmo a quente, leva quase três vezes isso. Fica para a fase 2.

### M7: memória

**Critério.** O desenho fixa os limites (50 MB em repouso, 100 MB com duas pastas de 100.000 itens) sem dizer qual medida vale. O critério adotado aqui é a **memória privada** do processo; o conjunto de trabalho é registrado ao lado, porque é o número que o Gerenciador de Tarefas mostra. Por esse critério a M7 está **atingida** (84,9 a 85,7 MB com duas pastas de 100.000 itens); pelo conjunto de trabalho (111 a 112 MB) não estaria.

`Get-Process` (memória privada, `PrivateMemorySize64`, e conjunto de trabalho, `WorkingSet64`), no mesmo processo da versão de desenvolvimento, com o vigia da M2 ligado.

| Situação | Memória privada | Conjunto de trabalho |
|---|---|---|
| Em repouso: uma pasta pequena e "Este Computador", 4 s depois de a janela aparecer | 38,8 MB | 65,8 MB |
| Duas pastas de 100.000 itens, uma em cada painel, 8 s depois (rodada 1) | 142,7 MB | 168,2 MB |
| idem, rodada 2 | 140,4 MB | 165,8 MB |
| idem, rodada 3 | 142,5 MB | 168,1 MB |
| Correção final (10/12, 07:31): duas pastas de 100.000 itens, 8 s depois, sem a correção (3 rodadas) | 149,4 / 153,6 / 146,6 MB | 178,1 / 179,1 / 172,2 MB |
| idem, com a correção (3 rodadas, alternadas com as de cima) | 155,2 / 154,7 / 151,1 MB | 181,3 / 180,8 / 177,2 MB |
| Grupo C (10/12, 12:15): duas pastas de 100.000 itens, 9 s depois, sem coleta forçada, antes da mudança (3 rodadas) | 147,4 / 143,4 / 144,2 MB | 173,9 / 170,1 / 170,8 MB |
| idem, depois da mudança (commit `5ac14a4`, 3 rodadas) | 85,3 / 85,7 / 84,9 MB | 111,5 / 112,0 / 111,3 MB |
| idem, depois da mudança, logo depois de uma coleta forçada (`GC.GetTotalMemory(true)`) | 85,4 / 85,9 / 85,2 MB | 111,8 / 112,4 / 111,8 MB |

**Em repouso: atingida** pela memória privada (38,8 MB, abaixo de 50 MB); pelo conjunto de trabalho (65,8 MB, que inclui as bibliotecas do .NET e do Windows divididas com outros processos) não seria. **Com duas pastas de 100.000 itens: não atingida** (cerca de 141 MB privada contra o limite de 100 MB). Não medi para onde vai a memória; o provável é a própria lista, em que cada item guarda nome, caminho completo, tamanho, datas e atributos. Na correção final (ordenar fora da interface) **continua não atingida**: 151 a 155 MB privada, 2 a 6 MB acima da mesma medição sem a correção (as pastas desta rodada não são as da Tarefa 24; só as duas linhas desta rodada se comparam entre si).

**Grupo C: com duas pastas de 100.000 itens, atingida pela memória privada (84,9 a 85,7 MB), não atingida pelo conjunto de trabalho (111,3 a 112,0 MB).** O censo da versão de desenvolvimento (`/do=censo`) mediu, por lista de 100.000 itens, 39,3 MB de memória gerenciada antes e 17,7 MB depois. O que saiu: o caminho completo de cada item (12,7 MB; o item guarda a pasta, um texto só para todos, e monta o caminho quando pedido), a chave de ordem igual ao nome (6,3 MB; agora é a própria string do nome quando dobrar não muda nada) e as extensões repetidas (3,1 MB; um texto por extensão). O que fica por lista: itens (7,0 MB), nomes (6,3 MB), entradas do modelo (3,9 MB) e o vetor (0,8 MB); a visão sem filtro já era o próprio vetor e a lista virtual não guarda linhas nem textos formatados. As pastas de teste têm nomes já minúsculos e só 4 extensões; com nomes em maiúsculas ou acentos a chave continua própria e a lista pesa mais.

### M8: a origem nunca some sem o destino conferido

Medido pelos testes automáticos (`build.cmd test`: **ALL PASS (462)**, mesma versão acima). Os que tratam de mover, de conflito e de falha:

- **Mover (`JobTests`):** `Move_SameVolume_RenamesNoCopy`, `Move_SameVolume_ExistingDifferent_Conflict`, `Move_SameVolume_ExistingFolder_MergesChildren`, `Move_SameVolume_IntoSameFolder_NoOp`, `Move_SameVolume_IntoOwnSubfolder_IsError`, `Move_SameVolume_FileVersusFolder_IsError`, `Move_SameVolume_DirLinkOverExistingFolder_Skipped`, `Move_SameVolume_Replace_OldGoesToBin_TokenInMovedEntry`, `Move_SameVolume_Replace_RenameFails_OldRestored`, `Move_SameVolume_RenameNotSameDevice_FallsBackToCopy`, `Move_SameVolume_Replace_LongDestPath_OldStillGoesToBin`, `Move_SameVolume_Replace_CancelWhileWaiting_KeepsMessageAboutAside`, `Move_CrossVolume_CopiesThenDeletesSource`, `Move_CrossVolume_VerifyFails_SourceKept`, `Move_CrossVolume_ErrorOnOne_ThatSourceKept_OthersMoved`, `Move_CrossVolume_RemovesEmptiedSourceDirs_KeepsNonEmpty`, `Move_CrossVolume_ReadOnlySource_Deleted`, `Move_CrossVolume_Replace_OldGoesToBin_TokenInMovedEntry`, `Move_CrossVolume_DeleteSourceFails_BecomesCopyWithError`, `Move_CrossVolume_Cancel_InFlightSourceKept`, `Move_IdenticalExisting_IsConflict_SourceKept`, `Move_DestIsSourceByAnotherPath_IsError_NothingTouched`, `Move_FileAppearsInEmptiedSourceFolder_FolderAndFileStay`, `Move_RepeatedAndNestedRoots_GoWithTheOuterOne`, `Move_RemovedSourceFolders_InJournal`.
- **Conflitos (`JobTests`, `RulesTests`):** `Resolve_Replace_OverwritesAndJournalsReplaced`, `Resolve_Skip_LeavesExisting_NoJournal`, `Resolve_KeepBoth_CreatesCounterName`, `Resolve_ReplaceIfNewer_OnlyNewerReplaced`, `Resolve_Subset_OthersStayPending`, `Resolve_Move_Replace_ThenSourceDeleted`, `Resolve_ExistingBecameFolder_Replace_IsError`, `Resolve_DestinationGone_CopiesPlainly`, `Resolve_Accumulates_WithRetry_OnePassAppliesAll`, `Resolve_DestinationChanged_ReplaceBecomesConflictAgain`, `Resolve_CancelBeforeRun_PutsBackConflictsAndErrors`, `Resolve_CancelDuringPass_UntreatedBackAsConflicts`, `Resolve_RenameFallsToCopy_CancelledThere_BackAsConflict`, `Resolve_InternalFailure_UntreatedBackAsConflicts`, `Resolve_Skip_DestinationGone_StillSkipped`, `Rules_AskAtEnd_Move_IdenticalIsConflict`, `Rules_FileVersusFolder_IsConflict`.
- **Falhas na gravação (`TransferTests`, `IoTests`, `UndoTests`):** `Transfer_Verify_Corruption_ThrowsAndCleans`, `Transfer_LargeFile_WriteFails_StopsReaderAndCleans`, `Transfer_LargeFile_ReadFails_PropagatesAndCleans`, `Transfer_OpenFails_NothingLeftBehind`, `Transfer_Replace_RecycleRefused_FailsAndKeepsOld`, `Transfer_Replace_CommitFails_OldFileRestored`, `Transfer_Replace_CommitAndRestoreFail_MessageSaysOldIsInBin`, `Transfer_Replace_FailedCopy_OldFileUntouched`, `Transfer_Replace_VerifyFails_OldFileUntouched`, `Io_Commit_ReplaceFails_ExistingIntact`, `Undo_ReplaceFailed_RestoresOldFromBin`.

**Atingida nos casos simulados:** em todos eles a origem continua quando a cópia falha, é cancelada ou não confere, e um arquivo substituído volta da Lixeira se a troca falha. Não foi simulado: tirar um pen drive de verdade ou a rede cair no meio de um mover (estão no roteiro manual).

### Medição anterior da M7 (Tarefa 15, só referência)

- Antes de haver a janela, a M7 não tinha sido medida. Como referência apenas: o processo do medidor, logo depois de o PathGrid copiar, usava às 01:31 (`task-15-bench-output-0131.txt`) 25,7 MB de memória privada (42,8 MB no conjunto de trabalho) depois dos arquivos grandes e 36,7 MB (59,0 MB) depois dos 10.000 arquivos pequenos; às 01:44 (`task-15-bench-output.txt`), 25,8 MB (42,4 MB) depois dos arquivos grandes; às 01:09, versão `85e0414` (`task-15-bench-output-0109.txt`), 32,5 MB (49,3 MB) e 41,8 MB (63,5 MB). Esses números incluem as listas que o próprio medidor monta para conferir as cópias, e não valem como medida da M7.
