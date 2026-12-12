# PathGrid

Gerenciador de arquivos para Windows com dois painéis e uma fila de cópia própria. A cópia é tudo ou nada (grava num
temporário e só então dá o nome final), pode conferir o que gravou, pausa, continua, espera um pen drive voltar e
desfaz com `Ctrl+Z`. Conflitos e erros ficam para decidir no fim, sem interromper a cópia. A janela não lê o disco:
as pastas são lidas fora dela.

Os números de velocidade (`docs\METAS-FASE1.md`) foram medidos só de e para SSD NVMe interno, num computador. Pen
drive, cartão de memória, disco USB, disco mecânico, pasta de rede e celular não foram medidos.

Feito em C# 5 para o .NET Framework 4.8, que já vem no Windows 10 e 11. Não precisa instalar nada para compilar.

## Instalar

`PathGridSetup.exe` é um arquivo só, com o programa dentro. Instala para o usuário atual, sem pedir senha de
administrador, em `%LocalAppData%\Programs\PathGrid`; cria o atalho no menu Iniciar e a entrada em Configurações >
Aplicativos instalados.

- **Atualizar:** rodar um instalador mais novo por cima. Se o PathGrid estiver aberto, o instalador pede que ele feche
  (pelo canal do próprio programa; numa versão antiga, como o X da janela) e espera até 15 s; com cópia em andamento o programa pergunta antes, e nada é encerrado à força.
- **Desinstalar:** por Aplicativos instalados, ou `PathGrid.exe /uninstall`. Pergunta se mantém as configurações. Um
  arquivo que o dono tenha posto na pasta do programa não é apagado.
- **Sem janelas:** `PathGridSetup.exe /quiet` e `PathGrid.exe /uninstall /quiet` (mantém as configurações); o código de
  saída 0 quer dizer que deu certo.
- O instalador não é assinado: o Windows pode mostrar o aviso do SmartScreen ao abrir um arquivo baixado.

## Um processo só

Abrir o PathGrid com ele já aberto não cria outra janela: a que existe vem para a frente. `PathGrid.exe C:\Pasta` faz o
painel ativo dela ir para a pasta (de um arquivo, para a pasta dele). A versão `dev` não segue essa regra.

## Fechar com cópias rodando (segundo plano)

Fechar a janela com cópia ou mover em andamento pergunta o que fazer: cancelar e sair, continuar copiando, ou
**Continuar em segundo plano**.

- Em segundo plano a janela some e o ícone do PathGrid aparece na área de notificação, com o andamento no texto dele
  (por exemplo `PathGrid: 42% (2 trabalhos)`).
- Um clique no ícone, ou abrir o PathGrid de novo, traz a mesma janela de volta; não abre outra.
- Quando tudo termina com a janela ainda oculta, um balão avisa e o programa sai alguns segundos depois.
- Se sobrar conflito ou erro a decidir, o programa não sai: o balão avisa e o ícone fica esperando o clique. O mesmo
  balão aparece se um trabalho pausar sozinho (disco cheio).
- A oferta só aparece com cópia ou mover rodando. Com só exclusão, desfazer ou renomear em andamento a pergunta é a de
  sempre.

## Repetir como administrador

Quando um item falha com acesso negado, a aba Erros da janela de detalhes do trabalho tem, além de **Tentar de novo**,
o botão **Repetir como administrador**.

- O PathGrid inicia uma cópia dele mesmo com permissão de administrador (o Windows mostra a pergunta de sempre, o
  UAC), só para refazer os itens que falharam com acesso negado; ela termina e sai. Não fica serviço nem tarefa
  agendada.
- O pedido vai num arquivo temporário que descreve só aquele trabalho (origem, destino e operação de cada item), e o
  resultado volta num arquivo ao lado; os dois são apagados no fim. A cópia elevada confere que o pedido é o mesmo que
  foi gravado (resumo SHA-256 na linha de comando) antes de fazer qualquer coisa.
- Respondendo "Não" na pergunta do Windows nada é alterado: os erros continuam na lista e a janela diz que a permissão
  não foi dada.
- O que a cópia elevada fizer entra no desfazer do trabalho, como o resto dele.
- Limites: num mover, as pastas da origem que ficarem vazias depois da repetição não são removidas; com a senha de
  outra conta de administrador, a Lixeira usada é a dessa conta; um item que já existe no destino segue a regra de
  conflito do trabalho e, se era "perguntar no fim", continua como erro para decidir com Tentar de novo.

## Ser o programa que abre pastas

Com o PathGrid instalado: **Mais comandos (…) > Opções... > Abrir pastas com o PathGrid**. A caixa liga e desliga na
hora. Num executável que não está na pasta de instalação ela aparece desligada, com o motivo (mas ainda deixa desligar
o que uma cópia solta tenha ligado). Para voltar atrás: desmarcar a caixa, ou `PathGrid.exe /restore`.

Pela linha de comando é a mesma troca:

```
PathGrid.exe /default:on     liga
PathGrid.exe /default:off    desliga
PathGrid.exe /restore        o resgate: o mesmo que desligar
```

- Grava só em `HKCU\Software\Classes` (abrir de `Folder`, `Directory` e `Drive`, explorar de `Folder`, e o `Win+E`).
  Antes de gravar guarda o estado anterior em `%APPDATA%\PathGrid\padrao-anterior.json` e um
  `restaurar-padrao.reg` ao lado, que desfaz tudo com dois cliques mesmo sem o programa.
- Desligar devolve o registro exatamente ao que era: conferido comparando a exportação de `HKCU\Software\Classes`
  antes de ligar e depois de desligar (idênticas).
- Desinstalar desliga antes de apagar os arquivos.
- Endereços que não são pastas do disco (Lixeira, Rede, `shell:`, `::{GUID}`) são repassados ao Explorer.
- **Não conferido ao vivo:** o que o Windows faz de fato com essas chaves nesta versão (duplo clique numa pasta da área
  de trabalho, `Win+E`, "abrir pasta" de outros programas) e se o repasse ao Explorer não volta para o PathGrid. As
  chaves vêm de relatos da comunidade, não de documento da Microsoft.
- Limites que não mudam: janelas de Abrir/Salvar dos outros programas, barra de tarefas e programas que chamam o
  Explorer diretamente.

## ZIP

No menu **Mais** (`...`):

- **Compactar para arquivo ZIP:** a seleção vira um ZIP na mesma pasta. Um item só dá o nome dele (`relatório.docx`
  vira `relatório.zip`); vários, o nome da pasta aberta. Se o nome já existe, nasce `nome (2).zip`.
- **Extrair aqui** e **Extrair para pasta "nome":** aparecem quando a seleção é só de arquivos `.zip`.

Os dois são trabalhos da fila, com progresso, pausa e cancelamento, e entram no `Ctrl+Z`.

- O ZIP é gravado num temporário e só ganha o nome quando está completo: cancelar, ou uma falha de leitura no meio de
  um arquivo, não deixa ZIP pela metade. O arquivo que nem pôde ser aberto (em uso, sem permissão) fica de fora, e o
  trabalho termina avisando qual foi.
- Extrair é uma cópia de dentro do ZIP: arquivo que já existe no destino segue a mesma regra de conflito das cópias
  (por padrão, decidir no fim). Cada arquivo é conferido com o tamanho e o CRC que o ZIP declara.
- Cancelar uma extração pergunta se o que já saiu fica. "Remover" desfaz o que ela criou (vai para a Lixeira onde há).
- O ZIP inteiro é recusado, antes de qualquer arquivo sair, quando: alguma entrada sairia da pasta de destino (`..`,
  caminho absoluto, letra de unidade, caminho de rede), tem `:` no nome ou um nome que o Windows não aceita; dois nomes
  se repetem; há senha; ou ele declara, extraído, mais de 1 GB e mais de 100 vezes o próprio tamanho (arquivo feito
  para encher o disco); ou ele declara mais de 500 mil itens (os três números estão em `src\Core\Tuning.cs`).
- Arquivos e ZIPs acima de 4 GB funcionam (ZIP64). Nomes com acento são gravados em UTF-8.
- Limites: não há ZIP dentro de celulares; atributos (oculto, somente leitura) não vão para o ZIP; na fila, o trabalho
  aparece com o verbo "Copiando".

## Renomear em lote

Com dois ou mais itens selecionados, `F2` (ou o botão Renomear) abre o diálogo de renomear em lote:

- **Regras**, nesta ordem: localizar e substituir (texto simples ou expressão regular do .NET, com `$1` na troca),
  maiúsculas e minúsculas, prefixo e sufixo, numeração (no início ou no fim; começa em, passo e dígitos). A numeração
  segue a ordem da lista na tela. A extensão fica de fora das regras, a não ser com "Aplicar também à extensão".
- **Prévia** de antes e depois, refeita a cada mudança. Conflito aparece em vermelho com o motivo: nome repetido, nome
  que já existe na pasta, caractere proibido, nome reservado do Windows, nome que termina com ponto ou espaço. Com
  conflito, o botão Renomear fica desligado.
- Trocas entre itens do lote (`a` vira `b` e `b` vira `a`) não são conflito: passam por um nome intermediário. Mudar só
  maiúsculas e minúsculas funciona.
- Tudo é aplicado de uma vez e um `Ctrl+Z` volta tudo. O desfazer só mexe no item que ainda está com o nome novo (e,
  sendo arquivo, com o mesmo tamanho e data); o que foi alterado depois fica como está.
- Se um item falha no meio (em uso, sem acesso), a renomeação para, o que já tinha sido renomeado volta ao nome
  anterior e a linha de estado diz qual item e por quê.

## Comparar pastas

`Shift+F2` (ou **Comparar pastas** no menu **Mais**) compara a pasta do painel esquerdo com a do direito e marca cada
linha, no fim da coluna do nome:

- **igual**: mesmo nome (sem diferenciar maiúsculas), mesmo tamanho e mesma data. Datas a até 2 segundos uma da outra
  contam como iguais (pen drives FAT e exFAT guardam a hora de 2 em 2 segundos).
- **diferente**, com o motivo: mais novo ou mais antigo, tamanho, conteúdo, ou tipo (arquivo de um lado, pasta do outro).
- **só aqui**: o item só existe neste painel.
- **pasta**: subpasta que existe dos dois lados. Só o nível aberto é comparado; o que há dentro delas não é olhado.
- **não comparado**: não deu para saber, e por isso nunca aparece como igual. Acontece com arquivo que não pôde ser
  lido, arquivo que mudou enquanto o conteúdo era lido, arquivo que só está na nuvem (ler o conteúdo baixaria o
  arquivo), item cujo par do outro lado está oculto e nomes que, na mesma pasta, só diferem em maiúsculas e não têm
  do outro lado o mesmo nome letra por letra.

A linha de estado mostra o resumo (iguais, diferentes, só à esquerda, só à direita, pastas, não comparados) e a de cada
painel, o que há de diferente do lado dele.

- **Comparar pelo conteúdo** (menu Mais): os arquivos de mesmo tamanho são lidos por inteiro, fora da janela, e
  comparados pelo resumo XXH64. Aí é o conteúdo que decide: mesmo conteúdo com datas diferentes conta como igual. A
  linha de estado mostra o andamento e `Esc` cancela.
- **Ignorar diferença de horas inteiras (fuso)** (menu Mais): datas a um número inteiro de horas uma da outra (até 26)
  contam como iguais. Serve para pen drives FAT, que guardam a hora local, depois de uma mudança de fuso ou de horário
  de verão. Desligada por padrão.
- **Selecionar diferentes** (`Ctrl+Shift+F2`): em cada painel, seleciona os diferentes e os que só existem ali. `F5` no
  painel ativo copia a seleção dele para o outro; onde o destino já existe, vale a pergunta de conflito das cópias
  (substituir, pular, só se for mais novo).
- `Shift+F2` de novo recompara. Um item que muda no disco depois da comparação perde a marca (o resumo avisa quantos
  mudaram) até recomparar. Ir para outra pasta em qualquer painel, ou **Encerrar comparação**, tira as marcas.
- Itens ocultos seguem **Itens ocultos** (`Ctrl+H`): escondidos, ficam fora da comparação; ligar ou desligar refaz a
  comparação.
- Limites: não compara dentro das subpastas; a comparação pelo conteúdo relê tudo a cada vez (não guarda resumos).

## Busca

`Ctrl+F` (ou **Buscar nesta pasta** no menu **Mais**) abre a caixa da busca do painel ativo. `Enter` procura pelo nome
a partir da pasta aberta, descendo às subpastas, sem travar a janela; os resultados entram na lista conforme chegam.

- Sem `*` nem `?`, vale o nome que **contém** o texto. Com eles, o nome inteiro tem de casar com o molde: `*.txt`,
  `foto?.jpg`, `rel*`. `*.*` casa tudo. Nos dois casos, sem diferenciar maiúsculas nem acentos (`relatorio` acha
  `Relatório.docx`). Pastas também são resultado.
- A linha abaixo da caixa mostra quantos resultados, quantas pastas foram vistas e quantas foram **puladas**. Pulada é
  a pasta que não pôde ser lida (sem permissão, caminho longo demais, sumiu no meio): a busca conta e segue adiante.
- `Esc` cancela a busca e deixa na lista o que já chegou. `Esc` de novo (ou voltar, subir, ir para outra pasta) fecha
  os resultados e mostra a pasta outra vez. `Ctrl+R` busca de novo.
- A lista de resultados funciona como uma pasta: selecionar e ordenar (já com os resultados chegando), filtrar
  digitando, abrir, copiar e mover para o outro painel (`F5`, `F6`), copiar e recortar, arrastar, excluir e
  propriedades. A coluna **Pasta** mostra onde cada item está, e **Abrir local do item** (`Ctrl+Enter`, ou o botão
  direito) vai para a pasta dele com ele selecionado.
- O que precisa de uma pasta só não vale nos resultados: colar, nova pasta, renomear, compactar e comparar pastas; e o
  outro painel não copia para dentro de um painel com resultados. A linha de estado avisa.
- Dois resultados de pastas diferentes com o mesmo nome não são copiados nem movidos juntos (um ficaria por cima do
  outro): a linha de estado diz o nome, e basta fazer um de cada vez.
- Junções e links simbólicos de pasta aparecem como resultado, mas a busca não entra neles (não há laço).
- Itens ocultos seguem **Itens ocultos** (`Ctrl+H`): escondidos, ficam fora dos resultados e as pastas ocultas não são
  percorridas; ligar ou desligar refaz a busca.
- Depois de mover, excluir ou desfazer, os resultados que não existem mais saem da lista (até 20 mil resultados; acima
  disso, `Ctrl+R`). A lista não acompanha o que outros programas mudam no disco.
- Limites: a busca é só pelo nome (não pelo conteúdo) e para ao juntar 100 mil resultados, avisando (os números estão
  em `src\Core\Tuning.cs`); voltar de uma pasta aberta a partir dos resultados mostra a pasta da busca, não os
  resultados.

## Miniaturas e modos de exibição

No menu **Visualizar**: **Ícones grandes** (`Ctrl+Shift+2`), **Ícones médios** (`Ctrl+Shift+3`) e **Detalhes**
(`Ctrl+Shift+6`), as mesmas teclas do Explorer. O modo é de cada aba, fica salvo com ela, e a aba nova nasce com o modo
da que estava na frente. **Este Computador** fica sempre em detalhes.

- Imagens, vídeos e os outros tipos que o Windows sabe mostrar aparecem com a miniatura (a mesma do Explorer, pedida
  ao Windows pelo `IShellItemImageFactory`). Programas e arquivos `.ico` mostram o ícone próprio. Pastas, atalhos,
  tipos sem miniatura e arquivos que estão só na nuvem ficam com o ícone grande do tipo (pedir a miniatura de um
  arquivo só na nuvem faria o Windows baixá-lo).
- A lista nunca espera uma miniatura: mostra o ícone do tipo e troca quando a imagem chega. Só o que está na tela é
  pedido, na ordem da tela; o que saiu da tela antes de começar é descartado. São 3 extrações ao mesmo tempo no programa,
  e a que não responde em 8 s deixa o item com o ícone do tipo.
- As miniaturas ficam guardadas em memória até 48 MB por aba; acima disso saem as menos usadas. Se o arquivo muda
  (tamanho ou data), a miniatura é pedida de novo. Sair da pasta cancela o que estava a caminho e solta as guardadas; a
  aba que vai para trás de outra para de pedir e guarda só a última tela (2 MB); fechar a aba solta tudo.
- Seleção, teclado, arrastar e soltar, renomear, comparar pastas (um ponto colorido no canto do item) e os resultados
  da busca funcionam nos três modos.
- Os números (tamanhos, limites e prazo) estão em `src\Core\Tuning.cs`.

## Abas

Cada painel tem as suas abas. `Ctrl+T` abre uma aba nova na pasta da que está na frente, `Ctrl+W` fecha, `Ctrl+Tab` e
`Ctrl+Shift+Tab` trocam e `Ctrl+Shift+T` reabre a última fechada. As teclas valem para o painel ativo. A faixa de abas
fica acima da barra de endereço e só aparece com duas ou mais; **Nova aba** também está no menu **Visualizar**.

- Na faixa: clique traz a aba para a frente, o **X** e o clique do meio fecham, arrastar muda a ordem, **+** (ou duplo
  clique no espaço vazio) abre outra, e o botão direito tem **Duplicar aba**, **Fechar as outras abas** e **Reabrir
  aba fechada**. Com abas demais para a largura, duas setas rolam a faixa.
- Cada aba guarda a pasta, o histórico de voltar e avançar, a ordem da lista, o modo de exibição, a seleção, o item em
  foco, a rolagem e o filtro. Uma busca continua rodando na aba em que começou, com outra na frente (a aba mostra **Busca: pasta**).
- A única aba do painel não fecha. Uma aba reaberta volta para o lugar em que estava, com a pasta, a ordem e o
  histórico (ficam guardadas as 10 últimas fechadas de cada painel, até sair do programa).
- `F5` e `F6` vão para a aba que está na frente no outro painel. A fila de cópias é uma só para todas as abas.
- **Comparar pastas** vale para as duas abas que estavam na frente quando começou: continua nelas com outra aba na
  frente e termina quando uma delas muda de pasta ou é fechada. **Selecionar diferentes** só age com as duas na frente.
- As abas abertas voltam ao abrir o programa, cada uma com a pasta, a ordem, o modo de exibição e o item em foco. Só a aba da frente de
  cada painel lista a pasta na abertura; as outras listam quando vêm para a frente, então uma pasta de rede lenta
  numa aba de trás não atrasa a janela. Se a pasta de uma aba sumiu, ela abre na pasta acima que existir, ou em
  **Este Computador**, e a linha de estado diz qual não abriu.
- Arrastar uma aba até o outro painel leva a aba para lá, com a pasta, o histórico, a ordem e o item em foco (a
  seleção e uma busca em andamento não vão). A única aba de um painel não sai dele.
- Arrastando arquivos (de uma lista ou do Explorer): parar cerca de 0,6 s sobre uma aba a traz para a frente; soltar
  direto sobre a aba copia ou move para a pasta dela, com as regras do soltar na lista (`Shift` move, `Ctrl` copia,
  sem tecla depende de ser a mesma unidade). Não dá para soltar numa aba de resultados de busca.
- Limites: 20 abas por painel (os números estão em `src\Core\Tuning.cs`); a seleção e o histórico não são guardados
  entre uma execução e outra.

## Ejetar uma unidade com pasta aberta

Com uma pasta de um pen drive ou SSD USB aberta, o **Ejetar** do Windows funciona: quando o Windows pergunta se pode
remover a unidade, o PathGrid solta o que segura nela (o acompanhamento da pasta, a listagem, a busca e as miniaturas
em andamento), nas abas dos dois painéis, e responde que sim.

- Removida a unidade, as abas que estavam nela vão para **Este Computador** e a linha de estado avisa.
- Se a remoção falhar (outro programa segura a unidade), as pastas são relidas e voltam a ser acompanhadas.
- Com um trabalho da fila (na fila, rodando ou pausado) nessa unidade, o PathGrid **recusa** a remoção e a linha de
  estado diz qual trabalho: uma cópia nunca é interrompida sem aviso.
- Limites: vale para unidades com letra (removíveis e discos fixos, menos a do Windows); renomear, nova pasta e
  desfazer em andamento não entram na conta da recusa.

## Celulares

Um celular ligado por cabo aparece em **Este Computador** e na barra lateral, na seção **Aparelhos**. Dá para entrar
nas pastas dele e copiar para o computador (F5 ou arrastar). Copiar para o aparelho funciona quando ele aceita; o
iPhone só deixa ler as fotos. O caminho aparece como `aparelho:\<nome>\<armazenamento>\<pasta>`.

O que não funciona com aparelhos, e por quê (o programa diz o motivo na hora):

- **Mover:** o aparelho não informa a identidade dos arquivos; sem ela a origem não pode ser apagada com segurança.
  Copie e apague depois no aparelho.
- **Excluir:** não há Lixeira nem desfazer.
- **Substituir** um arquivo que já existe no aparelho: use "manter os dois".
- **Abrir, Propriedades, Ctrl+C/Ctrl+X e o menu do Windows:** copie para o computador primeiro.
- **Conferir depois de copiar** para o aparelho: fica desligado nesse destino.

Nome repetido na mesma pasta do aparelho vira `nome (2)`; caractere que o Windows não aceita (`: ? * " < > | / \`)
vira `_`. Se o cabo sair no meio, a cópia termina, cada item que faltava mostra "O aparelho foi desconectado." e
nenhum arquivo pela metade fica no destino.

### Como testar com um iPhone

1. Ligue o iPhone por cabo e **desbloqueie a tela**.
2. No aviso do iPhone, toque em **Confiar** ("Confiar neste computador?") e digite o código. Sem isso o aparelho
   aparece, mas vazio.
3. No PathGrid, abra **Este Computador** (ou a seção Aparelhos): deve aparecer "Apple iPhone". Entre em
   `Internal Storage\DCIM` e nas pastas de fotos.
4. Selecione algumas fotos e um vídeo grande e copie para uma pasta do computador (F5). Confira tamanhos e datas.
5. Tire o cabo no meio de uma cópia grande: a cópia deve terminar com "O aparelho foi desconectado." e a pasta de
   destino não pode ter arquivo pela metade.
6. Tente copiar do computador para o iPhone: deve terminar com "O aparelho recusou a operação", sem travar.

Se o aparelho aparecer vazio: a tela bloqueou ou faltou confiar. Desbloqueie e atualize a lista com Ctrl+R.
Com Android, escolha "Transferência de arquivos" no aviso de USB do celular.

Sem celular, a versão de desenvolvimento aceita `/aparelho=<pasta>[:leitura][:lento]`, que mostra uma pasta do disco
como se fosse um celular.

## Limites medidos

Medidos num computador só (Windows 11, SSD NVMe, 4.291 fontes instaladas e as extensões de menu que ele tem), cada
medida repetida 5 vezes, na versão `dev`.

- **Abertura** (do início do processo até as duas listas pintadas): 293 a 303 ms. Antes era de 1,46 a 1,47 s só até a
  janela aparecer; 1,27 s disso era o Windows carregando a tabela de todas as fontes instaladas. Agora as fontes do
  programa são lidas direto dos arquivos delas, e a tabela só é carregada quando o programa sai da frente (ou vai para
  o segundo plano). Um componente que peça uma fonte pelo nome antes disso faz a janela esperar cerca de 1,2 s uma vez.
- **Menu do Windows** (botão direito), tempo para montar o menu com as extensões instaladas:

  | Seleção | Primeiro menu do processo, antes | Primeiro menu, agora | Menus seguintes |
  |---|---|---|---|
  | 1 arquivo | 917 a 925 ms (2.547 ms na primeira vez depois de ligar) | 177 a 186 ms | 77 a 90 ms |
  | 1 pasta | 910 a 925 ms (1.382 ms na primeira vez) | 108 a 116 ms | 62 a 73 ms |
  | 7 itens | 909 a 952 ms | 117 a 124 ms (243 ms numa das cinco) | 63 a 78 ms |

  O primeiro menu esperava o Windows carregar as extensões. Agora elas são carregadas 1,5 s depois de a janela
  aparecer, fora da thread da interface. Um botão direito antes disso ainda espera o tempo antigo. O menu continua
  sendo montado na thread da interface: uma extensão que trave trava a janela pelo mesmo tempo.
- **ngen** (imagem nativa no instalador) não foi medido nem usado: `ngen install` exige administrador, e o instalador
  é por usuário, sem pedir senha.

## Compilar

Na pasta do projeto, no Prompt de Comando ou no PowerShell:

```
cmd /c .\build.cmd          bin\PathGrid.exe
cmd /c .\build.cmd test     compila e roda os testes automáticos (bin\PathGridTests.exe)
cmd /c .\build.cmd dev      bin\PathGridDev.exe, com o condutor de teste e o vigia da interface
cmd /c .\build.cmd bench    bin\PathGridBench.exe, o medidor de velocidade de cópia
cmd /c .\build.cmd setup    bin\PathGrid.exe e o instalador bin\PathGridSetup.exe
```

As configurações ficam em `%APPDATA%\PathGrid` (`settings.json` e `logs\`). A versão `dev` usa `bin\dev-settings`.

## Testar

- **Automáticos:** `cmd /c .\build.cmd test` termina com `ALL PASS (n)`. Para rodar só alguns: `.\bin\PathGridTests.exe Nome1 Nome2`.
- **Condutor de teste:** `.\bin\PathGridDev.exe` aceita `/left=`, `/right=`, `/select=`, `/do=...`, `/shot=`, `/theme=`
  e `/exit` para dirigir a janela e tirar fotos sem mouse nem teclado (`src\App\DevDriver.cs`).
- **À mão:** o roteiro está em `docs\TESTES-FASE1.md`.
- **Metas medidas:** `docs\METAS-FASE1.md`.

## Onde estão o desenho e o plano

- Desenho: `docs\superpowers\specs\2026-12-09-pathgrid-design.md`
- Plano da fase 1: `docs\superpowers\plans\2026-12-09-pathgrid-fase1.md`

## O que ainda não tem

- Em celulares: mover, excluir, abrir no lugar e miniaturas.
- Nas miniaturas: ícones extra grandes, lista e blocos; a prévia do conteúdo nas pastas.
- Busca.
- Em comparar pastas: comparar dentro das subpastas.
- No ZIP: entrar num arquivo zip como se fosse pasta, extrair só parte dele, e zip com senha.
