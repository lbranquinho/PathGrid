# PathGrid — design

Data: 2026-12-09 · Dono: Leandro · Estado: aprovado pelo Leandro em 2026-12-09

Legenda usada no documento inteiro:
**[L]** = decidido pelo Leandro na conversa. **[C]** = escolha do Claude, ainda não discutida em detalhe; pode ser trocada.

---

## 1. Intenção e porquê

Um gerenciador de arquivos próprio para Windows 11, instalável, que possa substituir o Explorer no dia a dia. **[L]**

O motivo, nas palavras do Leandro: o Explorer "demora demais calculando os arquivos", "a forma com que ele trabalha não é boa", ele quer "algo mais rápido, mais dinâmico" e acha que o Explorer "tem poucas funções". O caso que disparou o projeto foi copiar fotos e vídeos de um iPhone para uma pasta do OneDrive: a janela de cópia ficou parada em "calculando" e depois mostrou quase duas horas de espera, sem deixar fazer nada além de cancelar.

O que "rápido" significa aqui (medido, ver Apêndice C):

- O teto de velocidade é do hardware. No caso do iPhone, os vídeos saíam a 34 MB/s constantes porque o cabo era USB 2. Nenhum programa passa disso; a solução é o cabo de 10 Gb/s (já indicado ao Leandro).
- O que o programa pode ganhar é o tempo que o Explorer desperdiça: espera pela contagem antes de começar, cópias simultâneas disputando o mesmo disco, paradas no meio para perguntar, recopiar o que já existe, e uma janela que não deixa agir.

## 2. Quem usa e onde

- Uma pessoa, um computador. Uso pessoal, sem distribuição. **[L]** Consequência: sem trava de licença, sem atualização automática, sem assinatura de código, testado só no Windows 11 dele.
- Máquina: Windows 11 Pro, build 26300 (canal Insider), placa ASUS ROG Strix B660-A Gaming WiFi D4, tema escuro. Tem o .NET Framework 4.8 com o `csc.exe` (C# 5); não tem SDK do .NET instalado.
- Discos: três SSDs NVMe internos (C:, D: "Jogos", E: "Arquivos"), todos NTFS. Nenhum HD mecânico e nenhuma unidade de rede mapeada em 2026-12-09.
- Aparelhos para teste **[C]** (suposição; o Leandro não confirmou): um iPhone 16 Pro ou Pro Max e um pendrive (já usado neste PC). HD externo, pasta de rede e celular Android são tratados como indisponíveis até ele dizer o contrário.
- Destinos comuns ficam dentro do OneDrive (`C:\Users\<usuário>\OneDrive\...`).
- O Leandro já mantém o BranksOptimizer (`outro projeto do autor`): C# 5, WinForms, um `.exe`, `build.cmd` com `csc.exe`, tema escuro/claro próprio, testes em um executável de console.

## 3. Objetivos, não objetivos, antiobjetivos

### Objetivos

1. Copiar, mover (recortar e colar), renomear e excluir com a menor espera possível, inclusive de pendrive, HD externo e celular. **[L]**
2. A cópia começa na hora; a contagem roda em paralelo. **[L]** (a dor) / **[C]** (a solução)
3. Navegar pastas mais rápido que o Explorer, em dois painéis lado a lado. **[L]**
4. Instalável, com opção de ser o gerenciador padrão. **[L]**
5. Ter as funções que faltam no Explorer: abas, miniaturas, busca em subpastas, renomear em lote, copiar só o que é novo, conferir a cópia, comparar pastas, zip como pasta. **[L]** ("pode incluir todas")
6. Nunca travar a interface.
7. Desfazer a última operação com `Ctrl+Z`. **[L]**

### Não objetivos

- Refazer (`Ctrl+Y`) e desfazer operações de sessões anteriores.
- Gravar arquivos e criar pastas dentro de celulares (a fase 3 copia do celular para o PC).
- Substituir as janelas de "Abrir" e "Salvar como" dos outros programas (o Windows não permite).
- Substituir a barra de tarefas, o menu Iniciar ou a área de trabalho. O `explorer.exe` continua rodando.
- Distribuir para outras pessoas; suportar Windows 10.
- FTP, SFTP, nuvens por API, formatos 7z/rar nativos (continuam disponíveis pelo menu de botão direito do Windows).
- Painel de pré-visualização de arquivos.
- O protocolo próprio da Apple (AFC, usado pelo iTunes). Fica como experimento futuro, sem promessa.
- Busca por conteúdo de arquivo ou índice de busca.
- Copiar permissões (ACL) e fluxos alternativos de dados (ADS). O destino herda as permissões da pasta, como numa cópia do Explorer.

### Antiobjetivos (o projeto falha se isso acontecer, mesmo "funcionando")

- **Perder dados.** Nunca apagar a origem antes de o destino estar completo; nunca sobrescrever sem regra escolhida; nunca deixar arquivo pela metade com nome de arquivo pronto.
- **Deixar o Windows sem abrir pastas.** A opção de padrão precisa ser reversível mesmo se o programa estiver quebrado ou removido.
- **Baixar arquivos do OneDrive sem o usuário pedir.** Listar, gerar miniatura, comparar ou buscar não pode disparar download de arquivos que estão só na nuvem.
- **Ser mais lento que o Explorer** em uma operação comum.
- **Interface travada** durante cópia ou listagem.

## 4. Restrições

- C# 5 e .NET Framework 4.8, compilado com o `csc.exe` que já vem no Windows. Sem NuGet, sem dependências externas, sem instalar ferramentas. **[L]** escolheu C#; **[C]** o resto, por ser o esquema que ele já usa. (C# 5 tem `async/await` e `Task`; não tem interpolação de string, `?.`, `nameof`.)
- Tudo o que o programa precisa do Windows é chamado direto (P/Invoke e COM), sem bibliotecas de terceiros.
- Interface em português do Brasil.
- O programa roda sem privilégio de administrador (manifesto `asInvoker`). Arrastar e soltar entre programas depende disso.
- Caminhos longos (mais de 260 caracteres) e nomes Unicode têm de funcionar em todas as operações (prefixo `\\?\` nas chamadas nativas, manifesto `longPathAware`).

## 5. Abordagens consideradas

### Forma do produto

| Opção | Troca | Resultado |
|---|---|---|
| Programa próprio, aberto no lugar do Explorer | Maior de fazer, muda o hábito; controla a listagem, o que permite não esperar a contagem e tratar o iPhone | **Escolhida [L]** |
| Só o motor de cópia, encaixado no Explorer (estilo TeraCopy) | Menor, mas a navegação continua lenta e o iPhone é muito difícil de integrar | Descartada |

### Tecnologia

| Opção | Troca | Resultado |
|---|---|---|
| 1. C# + WinForms no esquema do BranksOptimizer | Um `.exe` pequeno, reaproveita tema e controles, mesma velocidade de cópia (o limite é disco e USB). Abre em fração de segundo, não instantâneo; algumas dezenas de MB de RAM | **Escolhida [L]** |
| 2. Rust com janela nativa | O mais leve; interface inteira do zero, duas a três vezes mais trabalho, nada reaproveitado, cópia igual | Descartada |
| 3. Interface C# + motor em Rust | Duas linguagens para manter sem ganho mensurável | Descartada |
| Interface web (Electron/Tauri) | Pesada e lenta para abrir; o oposto do pedido | Descartada |
| .NET 8 + WinUI/WPF | Exige instalar SDK, executável maior, abre mais devagar | Descartada |

### Layout da janela

Três modelos foram mostrados (arquivo `.superpowers/brainstorm/276-1796831765/content/janela-principal.html`): A, dois painéis; B, um painel com abas; C, um painel com coluna de destinos. **Escolhido: A [L].**

## 6. A janela (layout A)

```
┌ PathGrid ─────────────────────────────────────────────────── ─ ☐ ✕ ┐
│ [Copiar → F5] [Mover → F6] [Renomear F2] [Nova pasta] [Excluir]  🔍     │
├───────────────────────────────────┬─────────────────────────────────────┤
│ ← → ↑  📱 iPhone › DCIM › 202601_a │ ← → ↑  C: › OneDrive › Fotos › iPh…│
│ Nome            Tamanho  Data      │ Nome            Tamanho  Data      │
│ IMG_1566.MOV     897 MB  01/01/26  │ 📁 202512_b              09/12/26  │
│▌IMG_1748.MOV     670 MB  23/01/26  │ 📁 202601_a              09/12/26  │
│▌IMG_1749.MOV     506 MB  23/01/26  │ 📁 202609_a              09/12/26  │
│ 3 selecionados · 1,6 GB            │ 28 pastas · 412 GB livres          │
├───────────────────────────────────┴─────────────────────────────────────┤
│ Copiando iPhone›202601_a → Fotos\iPhone16  ████░░░ 412 de ~1.900        │
│   34 MB/s · ~1h40 (ajustando) · iguais: 120 · conflitos: 3   [⏸] [✕]    │
│ Na fila: iPhone›202512_b → D:\Backup (espera o iPhone)    [▲] [▼] [✕]   │
└─────────────────────────────────────────────────────────────────────────┘
```

- Dois painéis iguais; um está ativo (destacado). `Tab` troca. `F5`/`F6` mandam a seleção do painel ativo para a pasta do outro. **[C]**
- A fila fica embaixo, recolhida quando não há cópias. **[C]** (o Leandro viu e não contestou)
- Selo de velocidade da conexão ao lado de dispositivos USB (ex.: "USB 2 · 480 Mb/s"). **[C]** (idem)
- Tema escuro e claro, seguindo o Windows por padrão, com troca manual. **[C]**

## 7. Arquitetura

Quatro camadas, com dependência só para baixo.

```
App    Program: instância única, argumentos, modos (/install, /uninstall, /restore, /elevated)
UI     MainForm, Pane (x2), FileList, AddressBar, QueuePanel, diálogos, Theme
Shell  ícones, menu de botão direito do Windows, área de transferência, arrastar e soltar,
       abrir arquivo, Lixeira, propriedades
Core   sem interface e testável: Locations, Fs, Copy (motor e fila), Ops, Settings
```

### 7.1 Lugares (a costura principal) **[C]**

Painéis e motor de cópia nunca falam direto com o disco. Falam com um **provedor de lugar**, que sabe: listar uma pasta entregando os itens aos poucos; abrir um item para leitura como fluxo; e, quando suportado, gravar, criar pasta, renomear e excluir. Cada provedor declara o que suporta.

- `Sistema de arquivos` (fase 1): discos, pendrives, HDs externos, pastas de rede.
- `Dispositivo portátil` (fase 3): iPhone e Android, pela API de Dispositivos Portáteis do Windows.
- `Zip` (fase 4): somente leitura.
- `Resultados de busca` (fase 4): lista virtual de itens de outros provedores.

Motivo: as fases 3 e 4 entram sem reescrever painel nem motor, e os testes usam um provedor falso em memória.

### 7.2 Threads **[C]**

- A thread da interface só desenha e trata entrada. Todo acesso a disco, dispositivo e rede roda em threads de trabalho.
- A interface não recebe um evento por arquivo. Ela consulta o estado dos trabalhos num temporizador (10 a 20 vezes por segundo) e redesenha só o que mudou.
- A fila é um serviço único do processo. Se um dia houver mais de uma janela, todas mostram a mesma fila. A fase 1 tem uma janela; nada na arquitetura pode impedir várias.

### 7.3 Lista de arquivos **[C]**

- Lista virtual: só as linhas visíveis existem como controle. Ponto de partida: o padrão do `PList` do BranksOptimizer (`ListView` com tema) em modo virtual; se não atingir as metas de velocidade ou de tema, troca-se por um controle desenhado à mão.
- Colunas: Nome, Tamanho, Data de modificação, Tipo. Ordenar pelo cabeçalho, pastas primeiro.
- Ícones por extensão, em cache, sem tocar o disco (`SHGetFileInfo` com `SHGFI_USEFILEATTRIBUTES`). Ícones próprios de `.exe`, `.lnk` e `.ico` carregam em segundo plano só para as linhas visíveis.
- A pasta se atualiza sozinha quando muda no disco (notificações de alteração, com agrupamento para não piscar).
- Arquivos do OneDrive que estão só na nuvem aparecem com um marcador de nuvem (atributos `RECALL_ON_DATA_ACCESS`/`OFFLINE`). Nada na listagem lê o conteúdo deles.

## 8. Comportamento

### 8.1 Navegação **[C]**

- Barra de endereço em trilha (clicar num trecho navega; `Ctrl+L` edita como texto, com autocompletar de pastas).
- Voltar/avançar (`Alt+←`/`Alt+→`), subir (`Backspace`), atualizar (`Ctrl+R`).
- "Este Computador" como raiz: discos fixos e removíveis com barra de espaço livre, unidades de rede, pastas do usuário (Área de Trabalho, Downloads, Documentos, Imagens), favoritos e, na fase 3, celulares.
- Favoritos: `Ctrl+D` adiciona a pasta atual; menu para abrir.
- Digitar filtra a lista do painel ativo (caixa de filtro; `Esc` limpa).
- Mostrar ocultos e de sistema: `Ctrl+H`.
- A janela lembra tamanho, posição, divisória e a pasta de cada painel.

### 8.2 Operações em arquivos **[C]**

- Abrir: `Enter` ou duplo clique usa o programa padrão do Windows; pastas e atalhos para pastas navegam.
- Botão direito: o menu nativo do Windows para os itens selecionados (o menu completo, com 7-Zip, Enviar para, Propriedades). Botão direito no vazio: o menu de fundo (Novo, Colar, Propriedades). Os comandos próprios ficam na barra e no teclado.
- Renomear no lugar com `F2` (a extensão fica fora da seleção inicial). Nova pasta com `F7` ou `Ctrl+Shift+N`.
- Excluir: `Del` manda para a Lixeira; `Shift+Del` apaga de vez, com confirmação. Exclusões grandes entram na fila como trabalhos, sem travar.
- `Ctrl+C`, `Ctrl+X`, `Ctrl+V` compatíveis com o Explorer nos dois sentidos (formato de lista de arquivos mais o efeito preferido copiar/mover).
- Arrastar e soltar entre os painéis e com outros programas. Regra igual à do Explorer: mesmo volume move, volumes diferentes copia; `Ctrl` força copiar, `Shift` força mover. O que é solto dentro do PathGrid passa pelo motor próprio.

### 8.3 Motor de cópia

**Início imediato. [L]/[C]** Ao criar um trabalho, um contador começa a percorrer a origem numa thread e vai entregando itens; a transferência começa no primeiro item entregue. Enquanto o contador roda, os totais aparecem como estimativa ("412 de ~1.900", "ajustando"). `F5`, `Ctrl+V` e soltar começam sem diálogo. `Shift+F5` abre opções antes (destino editável, regra de conflito, conferir). **[C]**

**Fila e disputa por dispositivo. [C]** Cada trabalho declara os dispositivos que usa: disco físico de origem, disco físico de destino, celular, servidor de rede. Os dispositivos são de dois tipos:

- **Exclusivos**, onde duas cópias juntas ficam mais lentas do que uma depois da outra: HD mecânico, pendrive e cartão de memória, celular, servidor de rede. Só um trabalho por vez em cada um.
- **Compartilhados**: SSD e NVMe. Aceitam vários trabalhos ao mesmo tempo (limite inicial de 3 por disco; ajuste do construtor).

Um trabalho começa quando todos os seus dispositivos exclusivos estão livres e os compartilhados têm vaga; senão espera na ordem da fila. Nesta máquina os três discos internos são NVMe, então cópias entre C:, D: e E: rodam juntas, e uma cópia longa do iPhone para C: não segura uma cópia de D: para C:.

Operações instantâneas não entram na fila: renomear, nova pasta, mover dentro do mesmo volume e excluir poucos itens para a Lixeira.

O usuário pode reordenar, pausar, retomar, cancelar e forçar "iniciar agora mesmo assim". O disco físico por trás de cada letra e o tipo dele são descobertos pelo Windows (`IOCTL_STORAGE_GET_DEVICE_NUMBER`, penalidade de busca e tipo de barramento).

**Transferência. [C]**
- Arquivos grandes: um por vez, com leitura e gravação em threads separadas ligadas por uma fila de blocos, para ler e gravar ao mesmo tempo. Leitura e gravação sem passar pelo cache do Windows, em blocos grandes, acima de um limite de tamanho. Abaixo do limite, E/S comum.
- Arquivos pequenos: em paralelo quando origem e destino são SSD; um por vez em HD, pendrive, rede e celular. O tipo do disco é detectado (penalidade de busca e tipo de barramento).
- Tamanhos de bloco, limite de "grande" e grau de paralelismo são ajuste do construtor, guiado pelas metas da seção 10.

**Gravação segura. [C]** Cada arquivo é gravado com nome temporário exclusivo terminado em `.tmp` (ex.: `IMG_1566.MOV.~pg-<GUID>.tmp`, criado só se o nome não existir; até 10/12/2026 era `IMG_1566.MOV.~pg.tmp`) e renomeado para o nome final só quando completo (e conferido, se a conferência estiver ligada). Cancelar ou falhar apaga o temporário. Efeito extra: o OneDrive não sincroniza `.tmp`, então não sobe arquivo pela metade (documentado pela Microsoft; o construtor confirma na prática).

**Mover. [C]** No mesmo volume é uma troca de nome, instantânea. Entre volumes: copia, confere se ligado, e só então apaga aquele arquivo da origem. As pastas de origem são removidas no fim se ficaram vazias. Falha em um arquivo nunca apaga a origem dele.

**Metadados. [C]** Preserva datas de modificação e criação e os atributos somente leitura e oculto. Não preserva ACL nem ADS. Atalhos de sistema para pastas (junções e links simbólicos de diretório) não são seguidos; aparecem no relatório como pulados. Links simbólicos de arquivo copiam o conteúdo do alvo.

**Conflitos (arquivo já existe no destino). [C]**
- Regra padrão, "decidir no final": a cópia não para. Se o existente é **igual** (mesmo nome relativo, mesmo tamanho, mesma data de modificação com tolerância de 2 s), é pulado e contado como "igual". Se é **diferente**, fica separado e a cópia segue. No fim, o trabalho mostra os conflitos com ações para todos ou um a um: substituir, pular, manter os dois (o novo vira `nome (2).ext`), substituir só se a origem for mais nova. Ao substituir, o arquivo antigo vai antes para a Lixeira, quando o destino tem Lixeira, para poder ser desfeito (seção 8.7).
- Isso faz de "copiar só o que é novo" o comportamento normal: repetir a mesma cópia transfere só o que falta. **[L]** pediu a função; **[C]** a forma.
- Regras que podem ser escolhidas antes (`Shift+F5` ou padrão nas opções): pular todos, substituir todos, manter os dois.
- Ao **mover**, um existente igual não é pulado automaticamente: vira conflito, porque pular implicaria apagar a origem com base numa suposição.

**Erros. [C]** Acesso negado, arquivo em uso, caminho inválido: o arquivo vai para a lista de erros e a cópia segue. No fim: tentar de novo, tentar como administrador (fase 2), ignorar. Se a origem ou o destino sumir (cabo solto), o trabalho pausa com aviso e retoma quando o dispositivo voltar.

**Espaço. [C]** Quando a contagem termina, se não couber no destino, o trabalho pausa e avisa. Um arquivo maior que o espaço livre vira erro daquele arquivo.

**Pausar e cancelar. [C]** Pausa em até cerca de 1 s (no limite de um bloco). Cancelar apaga o temporário em andamento; o que já terminou fica.

**Conferir a cópia. [L] pediu / [C] a forma.** Opção por trabalho, desligada por padrão, com padrão configurável. O resumo (xxHash64, implementado no projeto) é calculado sobre os dados lidos da origem durante a cópia, sem reler a origem. Depois de gravar e descarregar, o destino é relido sem cache e comparado. Se não conferir: erro "não confere", temporário apagado, origem preservada mesmo em mover.

**Relatório. [C]** Cada trabalho guarda resumo (copiados, iguais, conflitos, erros, velocidade média, tempo) visível na fila até ser dispensado, e uma linha num registro em `%AppData%\PathGrid\logs`.

**Velocidade e conexão. [C]** MB/s atual (média móvel de alguns segundos) e média. Para dispositivos USB, o selo mostra a velocidade negociada de verdade, lida do hub USB (Apêndice A, técnica já validada nesta máquina).

**Fechar com cópias ativas. [C]** Fase 1: pergunta se cancela ou mantém a janela. Fase 2 em diante: continua em segundo plano.

**Motor sem interface. [C]** O motor tem de rodar sem janela, para testes e para o medidor de desempenho.

### 8.4 Instalação, padrão, administrador (fase 2)

**Instalador. [L] pediu instalável / [C] a forma.** Um único arquivo de instalação, feito com o mesmo `csc.exe`. Instala por usuário, sem pedir administrador, em `%LocalAppData%\Programs\PathGrid`. Cria atalho no menu Iniciar e entrada em "Aplicativos instalados" com Desinstalar. Rodar um instalador mais novo atualiza por cima, fechando a instância aberta. Configurações em `%AppData%\PathGrid\settings.json`.

**Desinstalar. [C]** Nesta ordem: desfaz o registro de padrão, remove o início automático, apaga arquivos, atalhos e a entrada de desinstalação. Pergunta se mantém as configurações.

**Gerenciador padrão. [L] pediu / [C] a forma.** Uma chave liga/desliga nas opções.
- Efeito ao ligar: abrir pastas por duplo clique, `Win+E` e "abrir pasta" da maioria dos programas passam a abrir o PathGrid.
- Grava só em `HKCU\Software\Classes` (lista no Apêndice B). Antes de gravar, salva o estado anterior dessas chaves; desligar restaura esse estado exatamente.
- Endereços que não são pastas do sistema de arquivos (Lixeira, Rede, `shell:`, `::{GUID}`, `search-ms:`) são repassados ao `explorer.exe`.
- Resgate: `PathGrid.exe /restore` desfaz o registro mesmo sem abrir a janela, e um arquivo `.reg` de resgate fica salvo em `%AppData%\PathGrid\`.
- A cada início, o programa confere se o registro aponta para o executável atual.
- Limites que não mudam: janelas de Abrir/Salvar dos outros programas, barra de tarefas, e programas que chamam o Explorer diretamente.

**Instância única e segundo plano. [C]** Um processo só. Abrir outra pasta com o programa já rodando repassa o caminho ao processo existente e sai. Opção "manter pronto em segundo plano" (inicia com o Windows, ícone na bandeja, janelas abrem na hora); ligada por padrão quando o programa é o padrão. Pasta aberta de fora: navega o painel ativo; quando houver abas (fase 4), abre em nova aba; opção para abrir em nova janela.

**Administrador. [C]** Quando uma operação recebe acesso negado, o programa oferece "repetir como administrador". Isso abre um ajudante elevado (o mesmo executável em modo `/elevated`, com o aviso do UAC), que executa só aquelas operações com o mesmo código do Core, devolve o resultado e sai.

### 8.5 iPhone e celulares (fase 3) **[C]**

- Provedor sobre a API de Dispositivos Portáteis do Windows (a mesma via do Explorer), declarada no próprio código, sem DLL extra.
- O celular aparece em "Este Computador" ao ser conectado. As pastas listam aos poucos; os itens aparecem conforme chegam.
- A cópia começa enquanto o aparelho ainda está listando. Essa é a resposta direta à queixa do "calculando".
- Um arquivo por vez por aparelho (limite do protocolo). A fila trata o aparelho como um dispositivo exclusivo.
- A fase 3 copia **do celular para o PC**. Gravar arquivos e criar pastas no celular ficam fora (não há Android para testar, e no iPhone a pasta de fotos não aceita gravação).
- Excluir do celular, e portanto "mover" a partir dele, só é habilitado para o iPhone, e só se a validação no aparelho do Leandro mostrar que funciona. Sempre apaga depois de copiar e conferir. Em aparelhos não validados, excluir fica desativado.
- Android deve funcionar para leitura pela mesma API, mas fica marcado como não testado.
- A regra de "iguais" vale aqui também, usando nome, tamanho e data que o aparelho informa. A data do arquivo no PC recebe a data informada pelo aparelho.
- Selo de velocidade da conexão no aparelho.
- O que não se promete: ganho na demora por arquivo pequeno, que vem do próprio iPhone (média medida de 0,95 s por arquivo, mediana de 0,13 s).

### 8.6 Funções extras (fase 4)

Todas pedidas pelo Leandro **[L]**; a forma de cada uma é **[C]**.

1. **Abas em cada painel.** `Ctrl+T` abre, `Ctrl+W` fecha, clique do meio numa pasta abre em nova aba. Restauradas ao iniciar.
2. **Miniaturas.** Modo de exibição por painel, em grade, com três tamanhos. Usa o cache de miniaturas do Windows (cobre o que os codecs do sistema cobrem: JPG, PNG, HEIC, MOV, MP4). Carrega em segundo plano só o que está visível e cancela ao rolar. Não pode baixar arquivos que estão só na nuvem.
3. **Busca em subpastas.** `Ctrl+Shift+F` no painel. Por nome (texto simples = contém; aceita `*` e `?`), com filtros opcionais de tamanho e data. Os resultados chegam aos poucos num painel de resultados, cancelável, e aceitam as mesmas operações (copiar, excluir, renomear). Sem busca por conteúdo.
4. **Renomear em lote.** Com vários selecionados, `F2` abre o diálogo: buscar e substituir, prefixo e sufixo, numeração com zeros à esquerda, maiúsculas/minúsculas, data do arquivo, troca de extensão. Prévia ao vivo "antes → depois" com detecção de nomes repetidos. Aplica em duas etapas para permitir trocas entre nomes. Desfazer o último lote.
5. **Comparar pastas.** Compara as pastas dos dois painéis, com ou sem subpastas. Modo rápido (nome, tamanho, data) ou por conteúdo (resumo). Marca: só à esquerda, só à direita, diferentes, iguais. Botões para selecionar cada grupo, e daí `F5` copia.
6. **Zip como pasta.** `Enter` num `.zip` entra nele, somente leitura. Copiar de dentro extrai pela fila. Comandos "Compactar" (seleção para um zip novo) e "Extrair para o outro painel". Não grava dentro de zip existente.
7. **Copiar só o que é novo** e **conferir a cópia** já nascem no motor da fase 1 (seção 8.3).

### 8.7 Desfazer com Ctrl+Z (fase 1)

Incluído por decisão do Leandro **[L]**, depois que a revisão apontou que o programa começa operações sem confirmação. A forma é **[C]**.

`Ctrl+Z` desfaz a operação concluída mais recente, uma por vez, até as últimas 20 da sessão. A lista não sobrevive a fechar o programa.

| Operação | O que o desfazer faz |
|---|---|
| Renomear, renomear em lote | Volta os nomes anteriores |
| Mover | Move de volta (no mesmo volume é instantâneo; entre volumes vira um trabalho na fila, com as mesmas regras de segurança) |
| Copiar | Manda para a Lixeira só o que aquele trabalho criou; arquivos pulados como "iguais" não são tocados |
| Nova pasta | Remove a pasta (para a Lixeira, se já tiver conteúdo) |
| Excluir para a Lixeira | Restaura os itens da Lixeira |
| Substituir em conflito | Restaura o arquivo antigo, que foi para a Lixeira antes da substituição |

Regras:

- **Diário do trabalho.** Todo trabalho registra, por item, o que fez: criou, substituiu (e onde ficou o antigo), moveu de onde para onde, pulou. O desfazer lê esse diário. Por isso o diário é parte do motor desde a fase 1.
- **Conferência antes de desfazer.** Cada item só é desfeito se ainda estiver como a operação o deixou (mesmo tamanho e data). Os que mudaram são deixados como estão e listados.
- **Onde não há Lixeira** (alguns pendrives, rede, celular): ao escolher "substituir", o programa avisa que aquela substituição não poderá ser desfeita. O desfazer de uma cópia nesses lugares apaga de vez o que foi criado, com confirmação.
- **O que não se desfaz:** exclusão definitiva (`Shift+Del`) e operações de sessões anteriores.
- A barra de estado mostra o que foi desfeito (ex.: "Desfeito: mover 3 itens").

## 9. Fases

Cada fase termina num programa usável e tem o seu próprio plano de implementação. **[C]** (ordem apresentada ao Leandro, sem objeção)

| Fase | Entrega | Pronto quando |
|---|---|---|
| 1. Núcleo | Dois painéis, navegação, operações básicas, menu do Windows, área de transferência, arrastar e soltar, motor de cópia com fila, conflitos no fim, mover seguro, iguais pulados, conferir cópia, desfazer com Ctrl+Z, selo USB para discos | Leandro usa no dia a dia abrindo o `.exe` à mão; metas M1 a M5, M7 e M8 atingidas |
| 2. Instalação | Instalador, desinstalador, opção de padrão, instância única, segundo plano, repetir como administrador | Instala, vira padrão, volta atrás sem deixar rastro; metas M6 e M9 |
| 3. Celulares | Provedor de dispositivos portáteis, do celular para o PC; validado no iPhone, Android não testado | A cópia de fotos do iPhone do Leandro começa sem espera e repete transferindo só o que é novo |
| 4. Extras | Abas, miniaturas, busca, renomear em lote, comparar pastas, zip | Cada função passa no seu roteiro de teste |

## 10. Metas mensuráveis

Medidas na máquina do Leandro. As referências são o Explorer (o mesmo motor pode ser acionado por programa via `IFileOperation`) e o `robocopy /J`.

| # | Meta |
|---|---|
| M1 | Do comando ao primeiro byte gravado: menos de 1 s, com qualquer quantidade de arquivos (discos locais). No celular: começa assim que o primeiro arquivo é listado |
| M2 | A thread da interface nunca fica bloqueada por mais de 100 ms durante cópia ou listagem (vigia em compilação de desenvolvimento) |
| M3 | Arquivos grandes, disco a disco: vazão de pelo menos 95% do `robocopy /J` no mesmo par de discos |
| M4 | 10.000 arquivos de ~100 KB, SSD para SSD: tempo menor ou igual ao do Explorer; alvo 1,5 vez mais rápido |
| M5 | Pasta com 100.000 arquivos em NVMe: lista utilizável em menos de 1 s, rolagem fluida |
| M6 | Janela visível em menos de 0,5 s a frio; menos de 0,15 s com segundo plano ligado |
| M7 | Memória: menos de 50 MB em repouso; menos de 100 MB com duas pastas de 100.000 itens abertas |
| M8 | Testes de mover e de conflitos: em nenhuma falha simulada a origem é apagada sem destino completo e conferido |
| M9 | Ligar e desligar o padrão deixa o registro idêntico ao estado anterior (comparação de exportações) |

Se uma meta de velocidade não for atingida, o construtor relata o número obtido e a causa, em vez de dar a fase por concluída.

## 11. Testes **[C]**

- `build.cmd test` gera `PathGridTests.exe`, um executável de console próprio, no padrão do BranksOptimizer.
- O Core é escrito com teste primeiro: regra de dispositivos exclusivos e compartilhados na fila, operações instantâneas fora da fila, regras de conflito, segurança do mover, arquivo temporário, falha de conferência (com provedor falso que corrompe), desfazer de cada tipo de operação (incluindo itens alterados depois e destino sem Lixeira), caminhos (longos, Unicode, ponto ou espaço no fim), regras de renomear em lote, comparação de pastas.
- Testes de integração em pastas temporárias reais.
- `build.cmd bench` monta conjuntos de arquivos e mede M1, M3 e M4 contra as referências.
- A interface é testada à mão, com um roteiro por fase em `docs/` (no padrão do `TESTES-ADMIN.md`).
- A opção de padrão é testada com o script de resgate pronto antes de ligar pela primeira vez.

## 12. Riscos

| Risco | Tratamento |
|---|---|
| Hospedar o menu de botão direito do Windows em C# é delicado; extensões de terceiros rodam dentro do processo e podem derrubá-lo | Isolar com tratamento de falha; se uma extensão falhar, mostrar um menu próprio mínimo |
| E/S sem cache exige blocos alinhados e cuidado no último bloco | Técnica conhecida; coberta por testes com tamanhos não alinhados |
| Peculiaridades do iPhone na API de Dispositivos Portáteis (tamanhos estimados, exclusão) | Validar no aparelho real no início da fase 3; se o tamanho informado não for confiável, a regra de "iguais" usa nome e data |
| Chaves de registro do padrão vêm de relatos da comunidade e o Windows é build Insider | Validar na máquina; sempre reversível; resgate independente do programa |
| Início a frio do .NET 4.8 pode passar de 0,5 s | Modo segundo plano; relatar o número medido |
| Destino dentro do OneDrive: o sincronizador disputa disco e sobe tudo | Temporário `.tmp`; fora isso é comportamento do OneDrive, só documentado |
| Restaurar itens da Lixeira por programa é pouco documentado (é preciso achar o item pelo caminho original e pela hora da exclusão) | Validar logo no início da fase 1; se não for confiável, o programa guarda os arquivos excluídos e substituídos numa pasta de desfazer própria no mesmo volume |
| HD mecânico, pasta de rede e Android não estão disponíveis para teste (seção 2) | O código segue a regra e é coberto por testes com dispositivos falsos; no roteiro de cada fase esses caminhos ficam marcados "não testado em aparelho real" |
| Escopo grande | Quatro fases independentes; parar depois de qualquer uma deixa um programa usável |

## 13. Estrutura do projeto **[C]**

```
PathGrid\
  build.cmd        alvos: padrão, test, dev, bench, setup
  app.manifest     asInvoker, dpiAware, longPathAware
  src\Core\  src\Shell\  src\UI\  src\App\
  tests\
  assets\          ícone
  docs\            design, planos, roteiros de teste, referencia\
```

- Repositório git local, criado no início da implementação; `bin\` e `.superpowers\` fora do controle de versão.
- `Theme.cs` e `Controls\Basic.cs` do BranksOptimizer são copiados como ponto de partida do visual (é código do próprio Leandro) e adaptados; não há vínculo entre os dois projetos.

## 14. O que fica para o construtor

- Tamanhos de bloco, limite de arquivo "grande", paralelismo de pequenos (guiados por M3 e M4).
- Lista virtual sobre `ListView` ou controle próprio (guiado por M5 e pelo tema).
- Atalhos de teclado além dos citados, seguindo o costume do Explorer e do Total Commander.
- Desenho exato dos diálogos (opções de cópia, conflitos, renomear em lote, comparar).
- Formato do `settings.json` e do registro de atividades.
- Ícone do programa.
- Como mapear letra de unidade para porta USB (o Apêndice A cobre a leitura da porta).
- Instalador como executável separado ou como modo do próprio programa, desde que seja um arquivo só.
- Mistura de comandos próprios dentro do menu de botão direito do Windows, se for simples.

---

## Apêndice A — Ler a velocidade real de uma conexão USB (validado em 2026-12-09)

Script de referência que funcionou nesta máquina: `docs/referencia/usb-portas.ps1`.

- Abrir o hub raiz: `\\?\USB#ROOT_HUB30#<id>#{f18a0e88-c30c-11d0-8815-00a0c906bed8}` com `GENERIC_WRITE`, `FILE_SHARE_WRITE`. Não exigiu administrador.
- `IOCTL_USB_GET_HUB_INFORMATION_EX` = `0x220454`: número de portas no deslocamento 4 (USHORT).
- `IOCTL_USB_GET_PORT_CONNECTOR_PROPERTIES` = `0x220458`: propriedades no deslocamento 8 (bit 3 = conector Tipo-C), porta par USB2/USB3 no deslocamento 14.
- `IOCTL_USB_GET_NODE_CONNECTION_INFORMATION_EX` = `0x220448`: VID no deslocamento 12, PID no 14, velocidade no 23 (0 = 1,5 Mb/s, 1 = 12 Mb/s, 2 = 480 Mb/s, 3 = USB 3), é hub no 24, estado no 31 (1 = conectado).
- `IOCTL_USB_GET_NODE_CONNECTION_INFORMATION_EX_V2` = `0x22045C` (entrada: índice, tamanho 16, protocolos 7): protocolos suportados no deslocamento 8 (bit 2 = USB 3), sinalizadores no 12 (bit 0 = operando em SuperSpeed, bit 2 = operando em SuperSpeedPlus).
- Dispositivos atrás de hubs externos exigem descer a árvore (não validado ainda).

## Apêndice B — Chaves do gerenciador padrão (a validar)

Relatadas pela comunidade (projeto Files, relato 16251) e por guias; não há documento oficial da Microsoft com o conjunto completo.

- `HKCU\Software\Classes\Folder\shell\open\command` e `...\explore\command`: valor padrão `"<exe>" "%1"`, com `DelegateExecute` vazio para anular o do sistema.
- `HKCU\Software\Classes\Directory\shell\open\command` e `HKCU\Software\Classes\Drive\shell\open\command`: idem.
- `HKCU\Software\Classes\CLSID\{52205fd8-5dfb-447d-801a-d0b52f2e83e1}\shell\opennewwindow\command`: idem, para o `Win+E`.
- Risco conhecido: remover o programa sem desfazer essas chaves deixa o Windows sem abrir pastas. Daí o desinstalador desfazer primeiro e existir o resgate.

## Apêndice C — Medições de 2026-12-09 (cópia iPhone → OneDrive pelo Explorer)

- Vídeos de 300 MB a 1,2 GB: 33 a 34 MB/s constantes. O Windows mostrava o iPhone na porta `HS03` (USB 2.0, 480 Mb/s), embora a porta tenha par USB 3.
- 415 arquivos pequenos (756 MB no total) consumiram 6,5 dos 12,8 minutos medidos. Mediana de 0,13 s por arquivo, média de 0,95 s.
- Média geral: 15 MB/s.
- O aparelho é um iPhone 16 Pro ou Pro Max (USB 3 de até 10 Gb/s); o cabo era USB 2. Um cabo de 10 Gb/s foi indicado.
- Portas USB-C do PC: frontal de 10 Gb/s, traseira de 20 Gb/s.
- Curiosidade observada: o Explorer cria cada arquivo com um tamanho provisório de cerca de 63,6 GB e depois corrige. O PathGrid não faz isso.
- Presença de arquivos `.AAE` e `.HEIC` no destino indica que o iPhone está em "Manter Originais", sem conversão durante a cópia.
