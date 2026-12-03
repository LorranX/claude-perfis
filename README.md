# Claude Perfis

Aplicativo para Windows que abre o Claude Desktop oficial com duas ou mais contas em paralelo. Cada perfil extra usa uma sessão própria do Desktop e uma configuração própria do Claude Code.

## Instalação

A versão 1.4.0 foi validada no Windows 11 x64 com o Claude Desktop oficial instalado como pacote MSIX. O instalador inclui o runtime .NET e coloca o app na pasta do usuário atual. [Baixar o Claude Desktop](https://claude.com/download)

Baixe o arquivo `ClaudePerfis-1.4.0-win-x64.msi` na [página de versões](https://github.com/LorranX/claude-perfis/releases). O instalador desta versão não tem assinatura digital. Abra **Claude Perfis** pelo menu Iniciar.

1. Em **Links de login**, abra **Configurar no Windows**. Em **Aplicativos padrão**, escolha **Claude Perfis** para o protocolo **CLAUDE**.
2. Use **Novo perfil** e dê um nome para a segunda conta ou projeto. Selecione o perfil e clique em **Abrir no Claude Desktop**.
3. Entre com a conta desejada na janela do Claude. Se o navegador oferecer abrir o Claude Perfis, escolha no seletor o mesmo perfil em que iniciou o login.
4. Use **Principal** para abrir a sessão padrão ou selecione outro perfil para trabalhar em paralelo.

Para voltar a abrir os links diretamente no Claude Desktop, selecione **Claude** para o protocolo **CLAUDE** em Aplicativos padrão. Os perfis extras ficam em `%APPDATA%\ClaudePerfis-*` e permanecem no disco após a desinstalação.

## Histórico local e notificações

- Ao usar um perfil extra, o Claude Perfis procura no histórico local do Code as conversas e subsessões ativas da mesma conta e organização. O perfil pode reabrir automaticamente uma vez no primeiro login para carregar o histórico. Se já houver trabalho na janela, o app tenta preparar o histórico na próxima abertura.
- O histórico recuperado fica no computador. O Claude administra as sessões remotas e as notificações nativas. Ao clicar num aviso de conclusão, o Claude Desktop pode abrir a sessão Principal, mesmo quando outra janela gerou o aviso.
- Os perfis usam o mesmo usuário do Windows e têm acesso aos arquivos desse usuário. O funcionamento simultâneo do Cowork depende do Claude Desktop.

Claude Perfis é um projeto independente da Anthropic. A autenticação acontece no Claude oficial.

## Compilar

No Windows, instale o SDK .NET 10 e o WiX 6 (a versão 1.4.0 foi compilada com WiX 6.0.2). Execute os comandos abaixo no PowerShell, na pasta `windows`.

```powershell
dotnet run --project ..\tests\Smoke.csproj -c Release
dotnet publish ClaudePerfis.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:DebugType=None -o .\bin\publish
wix build Installer.wxs -arch x64 -d "PublishDir=$PWD\bin\publish" -pdbtype none `
  -out .\bin\ClaudePerfis-1.4.0-win-x64.msi
```
