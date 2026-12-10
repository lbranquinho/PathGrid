# PathGrid

Gerenciador de arquivos para Windows com dois painéis e uma fila de cópia própria. A cópia é tudo ou nada (grava num
temporário e só então dá o nome final), pode conferir o que gravou, pausa, continua, espera um pen drive voltar e
desfaz com `Ctrl+Z`. Conflitos e erros ficam para decidir no fim, sem interromper a cópia. A janela não lê o disco:
as pastas são lidas fora dela.

Os números de velocidade (`docs\METAS-FASE1.md`) foram medidos só de e para SSD NVMe interno, num computador. Pen
drive, cartão de memória, disco USB, disco mecânico, pasta de rede e celular não foram medidos.

Feito em C# 5 para o .NET Framework 4.8, que já vem no Windows 10 e 11. Não precisa instalar nada para compilar.

## Compilar

Na pasta do projeto, no Prompt de Comando ou no PowerShell:

```
cmd /c .\build.cmd          bin\PathGrid.exe
cmd /c .\build.cmd test     compila e roda os testes automáticos (bin\PathGridTests.exe)
cmd /c .\build.cmd dev      bin\PathGridDev.exe, com o condutor de teste e o vigia da interface
cmd /c .\build.cmd bench    bin\PathGridBench.exe, o medidor de velocidade de cópia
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

## O que a fase 1 ainda não tem

- Instalador.
- Opção de ser o gerenciador de arquivos padrão do Windows.
- Celulares (MTP).
- Abas.
- Miniaturas.
- Busca.
- Renomear em lote.
- Comparar pastas.
- Abrir e criar arquivos zip.
