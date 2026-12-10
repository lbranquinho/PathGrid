# PathGrid — Roteiro de testes manuais da Fase 1

Versão testada (commit): ______  ·  Data: ______  ·  Testador: ______
Windows: build ______  ·  Escala da tela: ______ %
Aparelhos disponíveis: [ ] pen drive exFAT  [ ] pen drive FAT32  [ ] porta USB 2  [ ] porta USB 3  [ ] pasta do OneDrive  [ ] disco rígido mecânico  [ ] pasta de rede

Este roteiro cobre o que os testes automáticos (`cmd /c .\build.cmd test`) e o condutor de teste (`cmd /c .\build.cmd dev`) não alcançam:
mouse e teclado de verdade, o Explorer do outro lado, pen drives, OneDrive e a aparência nos dois temas. Cada seção diz
primeiro o que o condutor de teste já conferiu e depois lista os casos para fazer à mão.

Os tempos esperados neste roteiro ("menos de um segundo", "menos de meio segundo") foram conferidos só em SSD NVMe
interno. Em pen drive, cartão, disco USB, disco mecânico e pasta de rede nada foi medido: anote o tempo visto, sem
tomá-lo como meta atingida. O que falta medir em cada aparelho está em `METAS-FASE1.md`, "O que falta medir em cada
tipo de aparelho".

## 0. Preparar

- [ ] Compilar com `cmd /c .\build.cmd` e abrir `bin\PathGrid.exe`.
- [ ] Criar uma pasta de testes num disco interno, com alguns arquivos pequenos, uma pasta com subpastas e um arquivo
      de alguns GB (para as cópias demoradas).
- [ ] Para a seção 4: uma pasta com 100.000 arquivos (pode ser gerada com um script; arquivos vazios bastam).
- [ ] Anotar o registro do programa (`%APPDATA%\PathGrid\logs\pathgrid.log`) antes de começar.

**Como registrar:** em cada caso, marque `[x]` se passou. Se falhou, escreva ao lado o que aconteceu e anexe a linha do
registro. Casos marcados **não testado em aparelho real** ainda não foram feitos por ninguém: são os primeiros a fazer
quando houver o aparelho.

## 1. Janela e tema

Conferido pelo condutor de teste: fotos da janela e dos diálogos nos dois temas (`/theme=dark|light`, `/shot=`).

1. [ ] **Divisória.** Arraste a divisória entre os painéis para os lados. Esperado: os painéis acompanham o mouse sem
   piscar e nenhum fica mais estreito que 280 px (na escala 100%). Dê dois cliques na divisória. Esperado: volta a dividir ao meio. Feche e
   reabra o programa: a divisão fica onde estava.
2. [ ] **Botão de tema.** Clique no botão de tema da barra de comandos. Esperado: a janela inteira troca entre claro e
   escuro (listas, cabeçalhos, barra de estado, fila, menus); reabrindo o programa, o tema escolhido continua.
3. [ ] **Barra de título escura.** No tema escuro, confira a barra de título da janela principal e dos diálogos (opções
   de cópia com `Shift+F5`, `Detalhes` da fila, confirmação de fechar com cópias). Esperado: todas escuras, sem faixa
   branca; no tema claro, todas claras.
4. [ ] **Dicas.** Pare o mouse sobre cada botão da barra de comandos. Esperado: dica em português, com o atalho quando
   houver.

## 2. Navegação, teclado e edição

Conferido pelo condutor de teste: `Ctrl+D`, `Ctrl+L`, `F2`, filtro e seleção pelas mensagens de tecla dentro do
processo. Teclado e mouse de verdade, só à mão:

1. [ ] **Enter e duplo clique.** Numa pasta, selecione uma subpasta e tecle `Enter`; volte e dê dois cliques nela.
   Esperado: o painel entra nela nos dois casos. Num arquivo `.txt`, `Enter` e o duplo clique abrem o programa padrão.
2. [ ] **Atalho `.lnk`.** Abra um atalho que aponta para uma pasta e outro que aponta para um arquivo. Esperado: o de
   pasta faz o painel entrar na pasta de destino; o de arquivo abre o arquivo.
3. [ ] **`Alt+Enter`.** Com um arquivo selecionado. Esperado: abre a janela de propriedades do Windows.
4. [ ] **`Ctrl+A`.** Esperado: seleciona todos os itens; a barra de estado mostra a contagem e o tamanho.
5. [ ] **Cabeçalho.** Clique em `Nome`, `Tamanho`, `Data de modificação` e `Tipo`. Esperado: a lista ordena pela
   coluna e o cabeçalho dela mostra a seta da direção; o primeiro clique em `Tamanho` e em `Data de modificação` põe os maiores e os mais novos primeiro, em `Nome`
   e `Tipo` a ordem é crescente; um segundo clique na mesma coluna inverte; pastas continuam antes dos arquivos em
   qualquer ordem. Em "Este Computador" o clique não muda a ordem.
6. [ ] **Renomear no lugar.** Selecione um arquivo e tecle `F2`. Esperado: a caixa de edição abre sobre o nome, com o
   nome selecionado sem a extensão. Digite outro nome e `Enter`: o arquivo é renomeado e `Ctrl+Z` desfaz. `Esc`
   cancela sem mudar nada.
7. [ ] **Teclas na caixa do nome.** Com a caixa do `F2` aberta, tecle `Alt+Esquerda`, `Alt+Direita` e `Ctrl+R`.
   Esperado: o painel não navega nem relê; o texto digitado continua na caixa.
8. [ ] **Filtro ao digitar.** Com a lista em foco, digite parte de um nome. Esperado: a caixa de filtro abre no rodapé
   do painel com as letras digitadas e a lista mostra só os itens que contêm o texto; `Backspace` apaga uma letra;
   `Esc` limpa o filtro e devolve o foco à lista. Sem filtro aberto, `Backspace` sobe uma pasta.
9. [ ] **Barra de endereço.** `Ctrl+L`, digite o caminho completo de uma pasta e `Enter`. Esperado: o painel abre a
   pasta. Um nome sem unidade vale a partir da pasta atual. O caminho de um arquivo abre a pasta dele com o arquivo
   selecionado.
10. [ ] **Caminho que não existe.** `Ctrl+L`, digite `C:\pasta-que-nao-existe\sub` e `Enter`. Esperado: a barra de
    estado diz "Não foi possível abrir C:\pasta-que-nao-existe\sub: ..." com o motivo do Windows e o painel vai para a
    pasta mais próxima que existe (aqui, `C:\`).
11. [ ] **Texto sem caminho.** Com "Este Computador" aberto, `Ctrl+L`, digite `Documentos\x` (algo que não é nome de
    unidade) e `Enter`. Esperado: "Não foi possível abrir Documentos\x: digite o caminho completo, começando pela
    unidade (por exemplo C:\)" e o painel fica onde estava.
12. [ ] **Histórico.** `Alt+Esquerda` e `Alt+Direita` voltam e avançam; `Ctrl+R` relê a pasta mantendo a seleção.

## 3. Favoritos

Conferido pelo condutor de teste (2026-12-10): `Ctrl+D` adiciona ("Adicionada aos favoritos: Fotos"), repetido diz
"Esta pasta já está nos favoritos.", em "Este Computador" diz "Abra uma pasta para adicioná-la aos favoritos."; o menu
do botão `Favoritos` lista as pastas na ordem em que foram adicionadas, com o nome da pasta de cima quando dois nomes
se repetem; um favorito cuja pasta foi apagada mostra "Não foi possível abrir ..." e o painel vai para a pasta mais
próxima que existe; `Remover dos favoritos` pelo botão direito tira o item sem navegar. Fotos em
`bin\t24-menu-*.png` e `bin\t24-remover-*.png`.

1. [ ] **Adicionar.** Abra uma pasta, clique na lista e tecle `Ctrl+D`. Esperado: "Adicionada aos favoritos: <nome>".
2. [ ] **Repetido.** Tecle `Ctrl+D` de novo. Esperado: "Esta pasta já está nos favoritos." e a lista não muda.
3. [ ] **Fora da lista.** Com o foco na barra de endereço (`Ctrl+L`), na caixa de filtro ou na caixa de edição do
   nome (`F2`), tecle `Ctrl+D`. Esperado: nada é adicionado.
4. [ ] **"Este Computador".** Tecle `Ctrl+D` com "Este Computador" aberto. Esperado: "Abra uma pasta para adicioná-la
   aos favoritos."
5. [ ] **Menu.** Clique no botão `Favoritos` (estrela) da barra de comandos. Esperado: o menu abre logo abaixo do botão
   com os favoritos, a dica de cada um mostra o caminho completo e, no fim, `Adicionar a pasta aberta (Ctrl+D)`. Sem
   favoritos, aparece "Nenhum favorito ainda" apagado. Confira nos dois temas.
6. [ ] **Abrir.** Escolha um favorito. Esperado: o painel ativo entra na pasta.
7. [ ] **Pasta que sumiu.** Apague ou renomeie, pelo Explorer, a pasta de um favorito e escolha-o. Esperado: a barra de
   estado diz "Não foi possível abrir ..." e o painel vai para a pasta mais próxima que existe; a janela não trava.
8. [ ] **Remover.** Clique com o botão direito num favorito do menu. Esperado: aparece `Remover dos favoritos`; ao
   escolher, a barra diz "Removida dos favoritos: <nome>" e o painel não muda de pasta.
9. [ ] **"Este Computador".** Depois de adicionar, abra "Este Computador" (ou tecle `Ctrl+R` nele). Esperado: os
   favoritos aparecem na lista depois das pastas do usuário e antes das unidades, na ordem em que foram adicionados.
10. [ ] **Persistência.** Feche e reabra o programa. Esperado: os favoritos continuam, na mesma ordem.

## 4. Pastas grandes (parte manual da meta M5)

Conferido pelo condutor de teste: `/do=m5` mede primeira pintura, lista completa ordenada, rolar ao fim e ordenar por
data com 100.000 itens (números em `METAS-FASE1.md`).

1. [ ] **Rolar à mão.** Abra a pasta de 100.000 arquivos e role com a roda do mouse, arrastando a barra de rolagem e
   com `Page Down` segurado. Esperado: a rolagem acompanha a mão, sem trancos nem linhas em branco.
2. [ ] **Ordenar por outra coluna.** Clique em `Data de modificação` e depois em `Tamanho`. Esperado: a lista reordena em menos de um
   segundo e a janela continua respondendo.
3. [ ] **Filtrar.** Digite um trecho de nome. Esperado: a lista filtra enquanto se digita, sem travar.

## 5. Menu de botão direito

Conferido pelo condutor de teste (2026-12-10): `/do=menuprobe` monta o menu do Windows pelo mesmo caminho do botão
direito (um arquivo, uma pasta, três arquivos, uma unidade em "Este Computador" e o fundo de uma pasta, com `Novo` e
`Propriedades`); `/do=menu:<png>` abre o menu de verdade pela mensagem `WM_CONTEXTMENU` (no ponto da linha e pelo
teclado), tira a foto e fecha sem escolher; `/do=menuverb:<verbo>` escolhe um comando sem mostrar o menu (`rename`
abriu a edição no lugar, `open` numa pasta navegou no painel, `delete` mandou para a Lixeira pelo motor e `/do=undo`
trouxe de volta, `properties` abriu a janela do Windows); um caminho acima de 259 caracteres mostra o menu próprio.
Observado: além do que o programa encaminha (excluir, renomear, recortar, copiar, colar, nova pasta e abrir), o menu
tem comandos em que o próprio Windows copia ou move sem passar pelo motor nem pelo desfazer (ver seção 13).

1. [ ] **Arquivo.** Clique com o botão direito num arquivo que não estava selecionado. Esperado: ele passa a ser o
   único selecionado e o menu do Windows aparece com `Abrir com`, `Enviar para`, `Propriedades` e as entradas do 7-Zip
   (se instalado), com os ícones.
2. [ ] **Submenus.** Pare sobre `Enviar para` e sobre `Abrir com`. Esperado: os submenus se preenchem.
3. [ ] **Vários itens.** Selecione três arquivos e clique com o botão direito num deles. Esperado: a seleção continua
   com os três e `Propriedades` mostra "3 arquivos".
4. [ ] **Propriedades.** Esperado: a janela do Windows abre e a janela do programa continua respondendo.
5. [ ] **Fundo da pasta.** Botão direito na área vazia da lista. Esperado: a seleção sai e o menu mostra `Novo`;
   `Novo > Pasta` cria "Nova pasta" com o nome em edição no lugar, e `Ctrl+Z` a remove.
6. [ ] **Excluir.** `Excluir` no menu de um arquivo. Esperado: "1 item enviado para a Lixeira." e `Ctrl+Z` o traz de
   volta. Com `Shift` segurado ao clicar, o programa pede a confirmação da exclusão definitiva.
7. [ ] **Renomear.** Esperado: começa a edição do nome no lugar (a mesma do `F2`).
8. [ ] **Recortar, Copiar e Colar.** `Copiar` num arquivo e `Colar` no fundo de outra pasta. Esperado: a cópia aparece
   na fila do programa e `Ctrl+Z` a desfaz. `Colar` no menu de uma pasta cola dentro dela.
9. [ ] **Abrir uma pasta.** Esperado: o painel entra nela (nenhuma janela do Explorer abre).
10. [ ] **Teclado.** Tecla Menu e depois `Shift+F10` com um item em foco. Esperado: o menu abre junto da linha; `Esc`
    fecha.
11. [ ] **Shift.** Botão direito segurando `Shift`. Esperado: aparecem os comandos estendidos do Windows.
12. [ ] **"Este Computador".** Botão direito numa unidade. Esperado: o menu da unidade; `Propriedades` abre a janela da
    unidade. Na área vazia, nenhum menu.
13. [ ] **Cabeçalho.** Botão direito no cabeçalho das colunas. Esperado: nenhum menu.
14. [ ] **Depois do menu.** Feche com `Esc` ou clicando fora. Esperado: a lista é relida sem perder a seleção nem a
    rolagem.

## 6. Área de transferência e arrastar

Conferido pelo condutor de teste (2026-12-10): `/do=clipcopy` grava a lista que `Get-Clipboard -Format FileDropList`
lê, com "Preferred DropEffect" 5; `/do=clipcut` grava 2; `/do=paste` cola o que `Set-Clipboard -Path` pôs lá; colar um
recorte move e esvazia a área; área presa por outro programa mostra a mensagem na barra de estado. O soltar foi
simulado dentro do processo (`/do=sobre:` e `/do=soltar`).

1. [ ] **Copiar no Explorer e colar aqui.** No Explorer, selecione dois arquivos e uma pasta e `Ctrl+C`; num painel,
   `Ctrl+V`. Esperado: os três itens aparecem; no Explorer continuam na origem; `Ctrl+Z` tira a cópia.
2. [ ] **Recortar aqui e colar no Explorer.** Selecione dois arquivos e `Ctrl+X` (a barra diz "2 itens recortados para
   a área de transferência."). No Explorer, `Ctrl+V` em outra pasta. Esperado: os arquivos saem da origem (o painel
   atualiza sozinho) e aparecem no Explorer.
3. [ ] **Recortar no Explorer e colar aqui.** Esperado: os itens são movidos; um novo `Ctrl+V` mostra "Não há arquivos
   para colar.".
4. [ ] **Colar em "Este Computador".** Esperado: "Escolha uma pasta primeiro." e nada acontece.
5. [ ] **Arrastar entre painéis, mesma unidade.** Arraste um arquivo para a área vazia do outro painel. Esperado: o
   cursor mostra mover; o arquivo sai de um lado e aparece no outro.
6. [ ] **Arrastar entre painéis, unidades diferentes.** Esperado: o cursor mostra copiar; o arquivo fica nos dois lados.
7. [ ] **Arrastar com `Ctrl`.** Mesma unidade. Esperado: cópia (sinal de mais); a origem continua.
8. [ ] **Arrastar com `Shift`.** Unidades diferentes. Esperado: mover; a origem some depois da cópia.
9. [ ] **Soltar sobre uma pasta.** Pare sobre uma linha de pasta do outro painel. Esperado: a linha fica destacada; ao
   soltar, o arquivo vai para dentro dela. Sobre uma linha de arquivo, o destino é a pasta do painel.
10. [ ] **Soltar uma pasta nela mesma.** Esperado: cursor de proibido; nada acontece.
11. [ ] **Mover para a própria pasta.** Solte na área vazia do mesmo painel. Esperado: nada acontece (nem trabalho na
    fila).
12. [ ] **"Este Computador" como destino.** Na área vazia, cursor de proibido; sobre uma unidade ou pasta, a linha fica
    destacada e o arquivo vai para a raiz dela.
13. [ ] **Do Explorer para um painel.** Arraste dois arquivos do Explorer. Esperado: mesmas regras de 5 a 9; o trabalho
    aparece na fila e `Ctrl+Z` o desfaz; ao mover, a origem só some quando o trabalho termina.
14. [ ] **De um painel para a Área de Trabalho.** Esperado: o Windows copia (outra unidade) ou move (mesma unidade);
    com `Ctrl`, sempre copia.
15. [ ] **Texto não é aceito.** Arraste texto de outro programa. Esperado: cursor de proibido.
16. [ ] **Arquivos virtuais.** Arraste (a) um arquivo de dentro de um .zip aberto no Explorer, (b) um anexo de e-mail e
    (c) uma foto de um celular ligado por cabo. Esperado: cursor de proibido, nada é copiado e a janela não trava.
17. [ ] **Atalhos de texto nas caixas.** Na barra de endereço, na caixa de filtro e na caixa do `F2`, use `Ctrl+C`,
    `Ctrl+X` e `Ctrl+V` em parte do texto. Esperado: os atalhos agem no texto; nenhum arquivo é copiado ou colado.

## 7. Lixeira e exclusão

Os testes automáticos (`Recycle_*`) usam a Lixeira de verdade da unidade do `%TEMP%` e tiram dela o que enviaram.
Observado em 2026-12-09 (Windows 11, compilação 26300): numa lista com um arquivo em uso no meio, o Windows para no
primeiro erro, por isso o programa chama o Windows de novo com os itens seguintes até cada um ter sido tentado (só o
arquivo em uso fica); uma pasta com um arquivo em uso dentro fica inteira no disco; caminho de exatamente 259
caracteres, nomes com acentos e outros alfabetos, arquivo oculto e somente leitura vão e voltam com os atributos.

1. [ ] **Excluir e desfazer.** Selecione dois arquivos e uma pasta, tecle `Delete`. Esperado: vão para a Lixeira sem
   pergunta ("3 itens enviados para a Lixeira."); `Ctrl+Z` traz todos de volta ao lugar.
2. [ ] **Excluir de vez.** Selecione um arquivo e tecle `Shift+Delete`. Esperado: a pergunta "Excluir "<nome>" de forma
   definitiva? Isso não pode ser desfeito." com o foco em `Cancelar` (um `Enter` desatento não apaga). `Cancelar` não
   muda nada; confirmando, o arquivo some e não vai para a Lixeira.
3. [ ] **Grande demais para a Lixeira.** Exclua (`Delete`) um arquivo maior que o limite da Lixeira daquela unidade
   (Propriedades da Lixeira). Esperado: o Windows pergunta se pode apagar de vez, na frente da janela do programa.
   `Sim`: o item some e o desfazer não o oferece. `Não` ou `Cancelar`: o item continua. Em nenhum caso o item some sem
   a pergunta.
4. [ ] **Vários itens, um grande demais.** Exclua juntos dois arquivos pequenos e um grande demais, e responda
   `Cancelar` à pergunta. Esperado: o grande continua no lugar e os pequenos vão para a Lixeira mesmo assim (o
   programa tenta cada item; `Cancelar` vale só para o item perguntado). Com dois itens grandes demais, a pergunta
   aparece para cada um, e os dois continuam se as duas respostas forem `Não` ou `Cancelar`.
5. [ ] **Lixeira desligada na unidade** ("Não mover os arquivos para a Lixeira"). Esperado: a mesma pergunta do Windows
   e os mesmos resultados.
6. [ ] **Nomes longos dentro de pasta curta** (nomes que passam de 259 caracteres). Esperado: o Windows pergunta ou
   recusa; a pasta nunca some calada.
7. [ ] **Itens de duas unidades na mesma exclusão.** Nesta fase a seleção de um painel fica numa pasta só, então a
   interface não monta essa seleção; o motor (`RecycleBin.Send`) aceita a lista e manda cada item para a Lixeira da
   unidade dele, o que não foi conferido com duas unidades de verdade. Para conferir à mão: exclua (`Delete`) um
   arquivo em C: e, sem fechar o programa, outro em D:; depois `Ctrl+Z` duas vezes. Esperado: cada `Ctrl+Z` traz de
   volta a exclusão mais recente, cada arquivo da Lixeira da sua unidade.

## 8. Painel da fila

Conferido pelo condutor de teste (2026-12-10): 2.000 arquivos de 1 MB copiados com `/do=copy` (foto do meio: barra,
"437 de 2.000", velocidade e tempo; foto final com a linha compacta "Concluído: 2.000 copiados · 1,1 GB/s · 2 s") sem
nenhuma linha `ui-stall`; seis trabalhos juntos nos dois temas (concluído com conflito, concluído limpo, pausado, dois
copiando e um "Na fila (espera E:\)"); `fechar:` mostrou a pergunta, cancelou tudo e a janela fechou sozinha sem
deixar temporário `.~pg-<GUID>.tmp`.

1. [ ] **Sem trabalhos.** Esperado: não há faixa da fila; os painéis ocupam a janela toda.
2. [ ] **Trabalho instantâneo.** Renomeie um arquivo ou mova outro na mesma unidade. Esperado: a fila não pisca.
3. [ ] **Copiando.** Copie (`F5`) uma pasta de alguns GB para outro SSD interno. Esperado: em menos de meio segundo aparece
   "Copiando <nome>", a barra anda, a contagem fica à direita ("412 de ~1.900" com til enquanto conta) e embaixo
   velocidade e tempo que falta, só quando fazem sentido.
4. [ ] **Pausar e continuar.** Esperado: a barra fica cinza, a linha diz "Pausado" e o botão vira continuar; ao
   clicar, volta a copiar de onde parou.
5. [ ] **Fila no mesmo dispositivo.** Comece mais cópias para o mesmo disco. Esperado: "Na fila (espera X:\)" com
   `Iniciar agora`, subir e descer; subir e descer trocam a ordem; `Iniciar agora` começa na hora.
6. [ ] **Cancelar.** X numa cópia em andamento. Esperado: nada é perguntado; a linha vira "Cancelado: N copiados" e
   `Ctrl+Z` desfaz o que foi copiado.
7. [ ] **Desfazer durante a cópia.** Com uma cópia longa em andamento (ou pausada, ou esperando na fila), renomeie um
   arquivo e tecle `Ctrl+Z`. Esperado: o nome volta ("Desfeito: renomear ..."), e a cópia continua sem mudança. A cópia
   só entra no desfazer quando termina; um `Ctrl+Z` depois disso desfaz a cópia. Logo depois de renomear, ou enquanto
   um desfazer de mover entre unidades ainda leva os arquivos de volta, `Ctrl+Z` responde "A última operação ainda está
   em andamento." e nada é desfeito.
8. [ ] **Conflito.** Copie para uma pasta com um arquivo de mesmo nome e outro conteúdo. Esperado: a linha continua
   cheia com "Concluído com 1 conflito" na cor de aviso e `Detalhes` em azul; não some com `Limpar concluídos`.
9. [ ] **Concluídos.** Termine sete cópias limpas. Esperado: só as cinco mais recentes ficam como linhas compactas;
   `Limpar concluídos` tira as limpas e o X tira uma.
10. [ ] **Muitas linhas.** Esperado: a faixa cresce até cerca de 40% da janela e daí em diante rola com a roda.
11. [ ] **Fechar com trabalho em andamento.** Com uma cópia grande rodando, feche a janela. Esperado: "Há 1 operação
    em andamento:" com a lista ("Cópia: <nome> → <pasta>") e "A janela fecha sozinha quando tudo tiver parado.";
    `Continuar copiando` (padrão, com `Enter`) mantém a janela; `Cancelar cópias e sair` mostra o cursor de espera e,
    na linha de estado, "Fechando: esperando 1 operação terminar: ... (cancelando)"; a linha da fila diz "Cancelando…"
    (sem o X) até a cópia parar; a janela continua respondendo e fecha sozinha quando a cópia parar, sem deixar
    temporário aleatório. Enquanto espera, `F5`, `Shift+F5`, `Shift+F6`, `F2`, `F7`, `Del`, `Shift+Del`, `Ctrl+Z`, `Alt+Enter`, o
    botão direito e `Substituir`/`Tentar de novo` nos detalhes não começam nada nem abrem diálogo ("A janela está
    fechando: nenhuma operação nova começa."). Com uma exclusão definitiva, um desfazer ou um renomear no meio, os botões
    são `Cancelar e sair`/`Continuar`; na exclusão definitiva a pergunta diz "o que já foi apagado não volta" e quantos
    itens já foram apagados.
    Conferido pelo condutor (2026-12-10): `/do=fechar:<png>:copiar`.
12. [ ] **Fechar com um dispositivo que não responde.** Copie para um pen drive lento e tire-o no meio (ou use o
    condutor: `/do=copiapresa:20000 /do=fecharpresa:<png>:esperar`); feche e escolha `Cancelar cópias e sair`.
    Esperado: passados 10 s a janela não fecha sozinha: pergunta "Ainda não terminou depois de 10 s:", com o que está
    preso e "Se sair agora:" (o temporário que fica e onde; a cópia pela metade). `Continuar esperando` (padrão) espera
    mais 10 s e pergunta de novo; se tudo parar nesse meio-tempo, a pergunta some e a janela fecha. `Sair assim mesmo`
    fecha, e o registro (`%APPDATA%\PathGrid\logs\pathgrid.log`) ganha "Fechar | saiu com a operação no
    meio: ..." e "temporário deixado: <caminho inteiro>". Conferido pelo condutor (2026-12-10), claro e escuro:
    `bin\r2-fechar-presa-claro*.png` e `bin\r2-fechar-presa-escuro*.png`.
13. [ ] **Fechar com pendências.** Termine uma cópia com um conflito sem decidir e feche. Esperado: "1 trabalho
    terminou com conflitos ou erros sem decisão. Ao sair, essas pendências são descartadas; nenhum arquivo é apagado
    ou alterado por isso." com `Sair` e `Voltar`.
14. [ ] **Desligar o Windows com uma cópia para pen drive lento.** Comece uma cópia de alguns GB para um pen drive
    lento e mande desligar o Windows. Esperado: a tela de encerramento do Windows mostra o PathGrid com "Terminando
    de cancelar cópias"; a cópia é cancelada; quando parar, a janela fecha e o Windows segue sozinho; não fica
    temporário `.~pg-<GUID>.tmp` no pen drive. Escolhendo `Desligar assim mesmo` na tela do Windows antes disso: o registro diz "o Windows
    encerrou a sessão: saiu com a operação no meio: ..." e o temporário deixado. Escolhendo `Cancelar`: a janela fica
    aberta com "O Windows não encerrou. O que estava em andamento foi cancelado; o que já tinha terminado ficou."
    Conferido só dentro do processo, com o condutor (`/do=sessao:espera|cancela|forcada`); a tela do Windows e o
    desligamento de verdade ficam para este teste manual.
15. [ ] **Dicas.** Esperado: dica em português em cada botão da fila.

## 9. Conflitos, erros e opções de cópia

Conferido pelo condutor de teste (2026-12-10), com `bin\t23`: `/do=copy` terminou com `conflitos=2` sem mudar o
destino; `resolve:replace`, `keepboth`, `skip` e `newer` fizeram o esperado e `/do=undo` trouxe de volta o conteúdo
antigo; um arquivo preso apareceu em `Erros` e `/do=retry`, já solto, o copiou. Fotos das abas e do diálogo de opções
nos dois temas.

1. [ ] **Abrir.** Copie dois arquivos para uma pasta com os mesmos nomes e outro conteúdo. Esperado: "Concluído com 2
   conflitos" e `Detalhes`; a janela abre na aba `Conflitos (2)` com tamanho e data dos dois lados e a coluna `Mais
   novo`. Os botões só ligam com uma linha selecionada.
2. [ ] **Substituir um.** Esperado: a linha sai na hora e a aba vira `Conflitos (1)`.
3. [ ] **Pular o outro.** Esperado: "Nenhum conflito pendente.".
4. [ ] **Fechar e conferir o disco.** Esperado: o trabalho volta à fila uma vez e termina; o primeiro arquivo tem o
   conteúdo novo e o segundo, o antigo.
5. [ ] **Desfazer.** `Ctrl+Z`. Esperado: o substituído volta ao conteúdo antigo (sai da Lixeira).
6. [ ] **Sem Lixeira.** Repita o caso 2 com destino num pen drive ou pasta de rede. Esperado: "Este local não tem
   Lixeira. A substituição não poderá ser desfeita." com `Substituir` e `Voltar`; `Voltar` não muda nada.
7. [ ] **Erros e tentar de novo.** Prenda um arquivo da origem em outro programa e copie. Esperado: aba `Erros (1)` com
   nome e motivo; parado sobre a linha, o mouse mostra numa dica o nome e o motivo inteiros. Solte o arquivo e
   `Tentar de novo`: o arquivo é copiado.
8. [ ] **Ignorar.** Repita o caso 7 e clique em `Ignorar`. Esperado: os erros saem da lista sem copiar e a linha da
   fila atualiza na hora: o título da linha deixa de contar "1 erro".
9. [ ] **Opções de cópia.** `Shift+F5` (copiar) e `Shift+F6` (mover). Esperado: o diálogo com `Destino`, `Se já
   existir`, `Conferir depois de copiar` e `Usar como padrão`; `Enter` confirma e começa; `Esc` cancela sem começar
   nada. Com `Substituir` e um destino sem Lixeira, a linha de aviso aparece.
10. [ ] **Usar como padrão.** Marque `Usar como padrão`, copie, feche e reabra o programa. Esperado: as escolhas vêm
    marcadas no próximo `Shift+F5`.

## 10. Motor de cópia e dispositivos

Os testes automáticos cobrem o motor em disco interno (NTFS): cópia com conferência, falhas simuladas, substituição
pela Lixeira, mover entre volumes. Pen drive e links simbólicos ficam para a mão. As regras de aparelho lento (um trabalho
por vez no mesmo aparelho, sem leitura à frente) só foram testadas com aparelho simulado; nenhuma velocidade foi
medida em pen drive.

1. [ ] **Pen drive exFAT ou FAT32: arquivo pequeno.** Copie um arquivo de poucos KB. Esperado: copia, e a data de
   criação no destino é a da origem.
2. [ ] **Pen drive: arquivo somente leitura.** Esperado: copia e continua somente leitura no destino.
3. [ ] **Pen drive: arquivo grande de tamanho "quebrado".** Copie um arquivo de mais de 16 MB cujo tamanho não seja
   múltiplo de 4096 bytes. Esperado: o tamanho no destino é idêntico, byte a byte (`certutil -hashfile` igual nos dois
   lados).
4. [ ] **Pen drive: substituir e desfazer.** Copie por cima de um arquivo que já existe e escolha `Substituir` (o
   aviso "Este local não tem Lixeira. A substituição não poderá ser desfeita." aparece antes). Esperado: o novo
   conteúdo fica no pen drive. Depois tecle `Ctrl+Z`: aparece "Este local não tem Lixeira. Apagar de vez o que foi
   copiado?"; recusando, "Nada foi desfeito." e o arquivo fica como está; aceitando, o arquivo copiado sai e o antigo
   não volta, como o primeiro aviso disse. Em nenhum caso algo some sem um dos dois avisos.
5. [ ] **Link simbólico de arquivo.** Num prompt elevado (ou com o Modo de Desenvolvedor), crie
   `mklink link.txt alvo.txt` e copie `link.txt`. Esperado: o destino recebe um arquivo comum com o conteúdo do alvo.
6. [ ] **Temporário órfão.** Comece a copiar um arquivo de alguns GB e encerre o programa pelo Gerenciador de Tarefas.
   Esperado: no destino fica um temporário com atributos normais (por exemplo, `<nome>.~pg-<GUID>.tmp`; versões antigas
   deixavam `<nome>.~pg.tmp`); o Explorer o mostra, mas a lista do PathGrid esconde o formato atual (aparece com `Ctrl+H`, que mostra
   os itens ocultos e de sistema). Para tirar, apague o temporário pelo Explorer ou pelo PathGrid com `Ctrl+H` ligado.
   Se copiar o mesmo arquivo novamente, a cópia usa outro nome temporário quando o antigo já existe; o órfão não é
   truncado nem substituído.
7. [ ] **Tirar o pen drive durante a cópia.** Esperado: a linha da fila mostra "Aguardando o dispositivo" em aviso;
   recolocando o pen drive, a cópia continua de onde parou. Se o próprio trabalho se pausar com um aviso, a linha
   mostra o aviso e `Continuar`, que retoma. Cancelar sempre encerra a linha.
8. [ ] **Selo USB, porta USB 2.** Ligue o pen drive numa porta USB 2. Esperado: com um painel no pen drive, o selo na
   barra de endereço mostra USB 2.
9. [ ] **Selo USB, porta USB 3.** O mesmo pen drive numa porta USB 3. Esperado: selo de USB 3. Um pen drive USB 2
   numa porta USB 3 continua mostrando USB 2, e a dica do selo diz "Esta porta aceita USB 3. O cabo ou o aparelho está
   limitando a velocidade."
10. [ ] **Remover com segurança.** Com um painel mostrando uma pasta do pen drive, use "Remover hardware com
    segurança". Esperado: o Windows pode dizer que o dispositivo está em uso (limite conhecido); saia da pasta ou
    feche o painel e tente de novo.

Sobre o selo USB (2026-12-09): `Usb_RemovableDrives_ReadWithoutError` passou sem pen drive; a leitura do hub foi
conferida com mouse, teclado e hubs externos (`docs\referencia\usb-portas.ps1`). Achado: a consulta
`IOCTL_USB_GET_NODE_CONNECTION_INFORMATION_EX` devolve velocidade 2 (480 Mb/s) para um hub em SuperSpeed numa porta
só USB 3; o bit 0 dos sinalizadores da consulta V2 é que indica USB 3, e `UsbSpeed` usa esse bit.

## 11. OneDrive

1. [ ] **Marca de "só na nuvem".** Abra a pasta do OneDrive com arquivos que estão só na nuvem. Esperado: a marca de
   nuvem nos itens só na nuvem, ícones dos tipos certos, e nada é baixado só por navegar (o ícone do OneDrive na
   bandeja não mostra transferência; os arquivos continuam "só online").
2. [ ] **Atalho para arquivo só na nuvem.** Um `.lnk` cujo alvo está só na nuvem. Esperado: o atalho fica com o ícone
   genérico e o alvo não é baixado.
3. [ ] **Arquivo grande para o OneDrive.** Copie um arquivo de alguns GB para a pasta do OneDrive. Esperado: enquanto
   copia, o OneDrive não envia o temporário `.~pg-<GUID>.tmp` (nenhum desse padrão aparece no site do OneDrive); só o arquivo
   final sobe, depois que a cópia termina.

## 12. Pastas que mudam por fora e lugares lentos

1. [ ] **Pasta aberta renomeada pelo Explorer.** Esperado: o painel vai para a pasta mais próxima que existe, e a
   barra de estado diz "Não foi possível abrir ..." com o caminho antigo.
2. [ ] **Pasta aberta movida ou enviada para a Lixeira pelo Explorer.** Esperado: o mesmo.
3. [ ] **Volume montado dentro de uma seleção.** **Não testado em aparelho real.** Monte um disco numa pasta vazia
   (Gerenciamento de Disco, "Montar na seguinte pasta NTFS vazia"), selecione essa pasta junto com outros itens e
   copie, mova e exclua. Esperado: a cópia entra no volume montado como numa pasta; mover entre volumes copia e apaga;
   nada fica pela metade sem aviso.
4. [ ] **Servidor que caiu.** Abra uma pasta de rede, desligue o servidor e clique com o botão direito numa pasta.
   Esperado: a janela espera o Windows desistir antes de mostrar o menu próprio (limite conhecido); depois volta a
   responder.
5. [ ] **Disco rígido mecânico.** **Não testado em aparelho real.** Copie 1.000 arquivos pequenos e um grande de um HD
   para um SSD e de volta. Esperado: a fila mostra o progresso, a janela responde e a conferência passa.
6. [ ] **Pasta de rede.** **Não testado em aparelho real.** Copie e mova de e para um compartilhamento. Esperado: tudo
   funciona sem Lixeira (o aviso aparece antes de substituir). Atenção: num compartilhamento que não informa a
   identidade dos arquivos, não há proteção contra copiar uma pasta para dentro dela mesma por outro caminho (outro
   nome do mesmo compartilhamento); links rígidos contam como o mesmo arquivo.

## 13. Limites conhecidos

- Caminhos com 260 caracteres ou mais: sem Lixeira, não abrem pela lista e ficam com o ícone genérico. A atualização automática da pasta passou a valer também neles (o programa é marcado como .NET 4.8 em `src\Core\TargetInfo.cs`; conferido pelo teste `Settings_LongPath_DotNetAcceptsOver260`, não ao vivo numa pasta longa).
- A ordem por nome é a ordem natural do próprio programa; pontuação pode ordenar diferente do Explorer.
- `Enviar para`, `Copiar para pasta...`, `Mover para pasta...` e `Mover para o OneDrive`, no menu de botão direito, são
  feitos pelo próprio Windows, fora da fila e do desfazer do programa.
- Uma extensão de menu de terceiros com defeito pode fechar o programa, como fecharia o Explorer.
- "Remover hardware com segurança" com um painel aberto no pen drive pode dizer que o dispositivo está em uso.
- Menu de botão direito numa pasta de um servidor que caiu: a janela espera o Windows antes do menu próprio.
- Fechar a janela não espera um verbo do Windows já rodando dentro do processo (`Enviar para` e os outros do menu de
  botão direito, aberto antes de pedir para fechar): fechar no meio dele o interrompe. Depois de pedir para fechar, o
  menu não abre.
- Saindo com `Sair assim mesmo`, ou se o Windows encerrar à força, o que ficou no meio fica como numa queda de energia:
  cópia, o temporário `.~pg-<GUID>.tmp` no destino (o registro diz o caminho); mover entre discos, a origem intacta e o temporário no
  destino; mover no mesmo disco com `Substituir`, talvez o antigo como `<nome>.~pg.old`; exclusão definitiva, o que já
  foi apagado não volta e o resto fica; desfazer, até onde chegou. A próxima abertura não apaga esses temporários
  (veja o item 6 do bloco 10 para tirar à mão).
- Um temporário num dispositivo que sumiu no meio da gravação (pen drive puxado, ou que parou de responder) não pode
  ser apagado na hora: ele volta com o pen drive. A linha da fila e os detalhes avisam "Ficou um arquivo temporário em
  <caminho>; pode apagá-lo.", e o registro guarda o caminho. Se o mesmo trabalho tentar de novo quando o dispositivo
  voltar, ele apaga antes a sobra que ele mesmo deixou e o aviso sai; só apaga se o arquivo naquele nome ainda tiver a
  identidade lida quando foi criado (se outro arquivo tomou o nome, ou se o dispositivo não informa identidade, nada é
  apagado e o aviso continua). Outra cópia do mesmo arquivo para o mesmo lugar reserva um nome novo e não toca em
  temporário que não é dela. O nome do temporário é registrado antes de o arquivo ser criado: sair no meio nunca deixa
  um temporário sem o caminho no aviso e no registro.
- Uma janela de Propriedades do Windows aberta antes de fechar o PathGrid fecha junto quando o processo sai (ela
  roda dentro dele). Depois de pedir para fechar, `Alt+Enter` não abre outra.
- Um dispositivo que ignora o cancelamento do Windows segura a janela até o dono escolher `Sair assim mesmo`.
- Exclusão definitiva (arquivo, link ou pasta): o caminho é lido uma vez, para abrir a pasta onde o item está; dali em
  diante cada item é aberto pelo nome a partir da pasta que o contém e sai pelo próprio handle. Trocar uma junção, uma
  unidade de `subst` ou de rede, ou renomear uma pasta de cima, durante a exclusão ou numa pausa, não desvia nada: sai
  o que estava na pasta aberta no começo. A pasta onde o item está e cada pasta percorrida ficam presas enquanto isso
  (o Windows recusa renomeá-las ou apagá-las). Num trabalho com vários itens, o lugar de verdade de cada pasta é
  guardado quando o trabalho a vê pela primeira vez; se depois o caminho levar a outro lugar, os itens que faltam dali
  não são apagados ("O caminho passou a levar a outro lugar; nada foi apagado ali."), e se o lugar não informar nem
  identidade nem caminho final a exclusão não começa. Limite: o lugar é fixado quando o trabalho começa, não quando a
  seleção foi feita; uma troca entre selecionar e confirmar não é percebida.
- Mover entre discos: a origem só é apagada se ainda for o arquivo que foi lido (mesma identidade, com o tamanho
  copiado). Se outro arquivo foi posto no lugar dela depois da leitura, ele fica, e o item aparece com "Copiado, mas não
  foi possível apagar a origem: no lugar dela há agora outro arquivo, ou ela mudou depois de copiada." Num lugar que
  não informa a identidade do arquivo (certos compartilhamentos de rede), a origem nunca é apagada pelo caminho: fica
  intacta, o mover vale como cópia e o item aparece com "…este lugar não informa a identidade do arquivo, e sem ela não
  dá para confirmar que a origem ainda é o arquivo copiado."; tentar de novo dá o mesmo resultado, e apagar a origem
  fica com o dono. Conferido só com o provedor de teste: falta repetir num compartilhamento de rede de verdade.
  Um link dentro da pasta escolhida (junção, link simbólico) nunca é seguido: sai só o link, e o que ele aponta fica.

## Resultado

| Bloco | Passou | Falhas (resumo) |
|---|:-:|---|
| 0. Preparar | [ ] | |
| 1. Janela e tema | [ ] | |
| 2. Navegação, teclado e edição | [ ] | |
| 3. Favoritos | [ ] | |
| 4. Pastas grandes | [ ] | |
| 5. Menu de botão direito | [ ] | |
| 6. Área de transferência e arrastar | [ ] | |
| 7. Lixeira e exclusão | [ ] | |
| 8. Painel da fila | [ ] | |
| 9. Conflitos, erros e opções | [ ] | |
| 10. Motor de cópia e dispositivos | [ ] | |
| 11. OneDrive | [ ] | |
| 12. Pastas que mudam e lugares lentos | [ ] | |
