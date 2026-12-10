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

## Ser o programa que abre pastas

Por enquanto só pela linha de comando (a chave nas opções ainda não existe):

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

- Segundo plano e repetir como administrador.
- A chave de "gerenciador padrão" nas opções (hoje só pela linha de comando).
- Celulares (MTP).
- Abas.
- Miniaturas.
- Busca.
- Renomear em lote.
- Comparar pastas.
- Abrir e criar arquivos zip.
