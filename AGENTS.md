# Instrucoes nativas do Codex

Fonte de sincronizacao: `AutoUpdater/CLAUDE.md`. Nao altere os originais Claude ao manter este porte.
Leia tambem os AGENTS.md ancestrais e o [AGENTS.md do workspace](../AGENTS.md), mesmo se a sessao iniciou neste repositorio Git filho.

Estas instrucoes sao completas para o Codex. Nao e necessario abrir o CLAUDE.md
original para segui-las. As adaptacoes abaixo prevalecem sobre mecanismos do Claude
descritos no conteudo sincronizado: ferramentas, modelos, cache, limites de contexto,
permissoes, plugins, metricas e hooks precisam de suporte verificado no cliente Codex.
Herde o modelo da sessao, sem aplicar aliases ou guardas Anthropic. Use apply_patch
para editar, rg para buscar e PowerShell para comandos. Leia regras paths explicitamente.
O progresso de prompts usa prompts/em-execucao/E###/ e sua trava comum, conforme
prompts/em-execucao/README.md. Adquira a tarefa com execucao-prompt.ps1 antes de editar.
Autorizacoes, aprovacoes e controle de sessao ficam em .codex/state/, separados do Claude.
Use o id real CODEX_THREAD_ID e -Sessao
quando aceito; nunca reutilize marcadores de autorizacao ou revisao de outra sessao.
Para subagentes, use colaboracao nativa e contexto independente na revisao.
Hooks locais so executam em clientes locais apos revisao e confianca do usuario.
Em sessao orquestrada, cumpra as verificacoes explicitamente. A ausencia de hooks
nao dispensa autorizacao de linguagem, testes, revisao, rede ou horario de push.
Nao presuma LSP ou plugins disponiveis; confira ferramentas, XAML e linker.xml.
Comandos que iniciam claude ou dependem dele sao especificos do cliente Claude;
nao os execute como inicializacao do Codex.
O conteudo sincronizado abaixo preserva as regras de negocio e autorizacao.
Se a injecao destas instrucoes nao terminar no comentario CODEX-INSTRUCTIONS-END,
leia este AGENTS.md completo pelo sistema de arquivos antes de trabalhar. Uma sessao
ja aberta ou orquestrada pode manter um limite menor que o configurado no projeto.

## Instrucoes sincronizadas

# AutoUpdater: atualizacao automatica de aplicativos

Solucao .NET 10 multiplataforma (Windows, Linux, macOS) para atualizacao automatica:
verificar versao nova online, baixar e instalar os arquivos, de forma integrada e
transparente para o usuario final. Deve continuar simples e pequena, compilavel em
Native AOT quando possivel. Regras compartilhadas em `../AGENTS.md`.

Cinco projetos daqui entram no `Sindarin.sln`: mudanca de API afeta o Sindarin.

## Fluxo

O programa cliente usa **AutoUpdaterHelp** para verificar se ha atualizacao; se houver,
**AutoUpdaterHelp** inicia o executavel do **AutoUpdaterConsole** (ou GUI), que baixa o
`.zip` da nova versao e substitui os arquivos em disco usando o **AutoUpdaterModel**.

```
Programa do usuario
    -> referencia AutoUpdaterHelp
        -> referencia AutoUpdaterModel
            -> BaseLibrary.*
AutoUpdaterHelp (em runtime)
    -> inicia processo: AutoUpdaterConsole.exe (ou GUI)
        -> referencia AutoUpdaterModel
```

## Projetos

### AutoUpdaterModel (`src/AutoUpdateModel`), Class Library
Logica central, referenciada pelos demais.
- `Services.ProcessArg`: processa e valida os argumentos de linha de comando
  (versao antiga, versao nova, URL de download, pasta de instalacao, e-mail para
  reporte de erros, nome do programa).
- `Services.ReplaceFiles`: apaga a versao antiga na pasta de destino, descompacta o
  `.zip` e, fora do Windows, da permissao de execucao ao binario (`chmod 700`).
- `Services.CheckOS`: Windows = 0, Linux = 1, macOS = 2.
- Dependencias: `BaseLibrary.Console`, `BaseLibrary.File`.

### AutoUpdaterConsole (`src/AutoUpdaterConsole`), executavel
CLI que executa a atualizacao; iniciado como processo filho pelo programa atualizado.
- Recebe os 6 argumentos acima; verifica conectividade; baixa o `.zip` com barra de
  progresso; chama `ReplaceFiles`; em erro, mensagem em vermelho e opcionalmente
  e-mail via `ExceptionMethods.SendException`.
- Dependencias: `AutoUpdaterModel`, `BaseLibrary.Console`, `BaseLibrary.HTTP`,
  `BaseLibrary.Exception`.

### AutoUpdaterHelp (`src/AutoUpdateHelp`), Class Library
Biblioteca referenciada pelo programa que precisa ser atualizado.
- `AutoUpdater.HasNewVersion(urlVersion, frequency)`: respeita frequencia minima de
  verificacao; baixa o arquivo remoto de versao, compara com a versao do assembly e
  retorna versao e URL se houver atualizacao.
- `AutoUpdater.VerifyUpdateOfAutoUpdater(downloadNotifier)`: atualiza o proprio
  AutoUpdater na subpasta `AutoUpdater/` do programa antes de usa-lo.
- `AutoUpdater.Update(verOnline, urlToUpdate, emailToReportIssue, downloadNotifier)`:
  localiza o executavel (Console ou GUI conforme o OS) e o lanca com os argumentos.
- Dependencias: `AutoUpdaterModel`, `BaseLibrary.HTTP`.

Arquivo de versao remoto:
```
<numero_da_versao>
<url_windows>
<url_linux>
<url_macos>
```

## Comandos

- `dotnet build AutoUpdater.sln --no-restore`
- `dotnet test AutoUpdater.sln --no-restore`
- Compatibilidade AOT: skill `dotnet-aot-compat` do plugin `dotnet-upgrade`.

<!-- CODEX-INSTRUCTIONS-END -->
