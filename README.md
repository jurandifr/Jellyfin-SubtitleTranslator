# Tradutor de legendas para Jellyfin

Plugin para Jellyfin Server 10.10.x que oferece traduções de legendas SRT externas e de faixas de texto embutidas no vídeo. A tradução usa um modelo servido por uma API compatível com OpenAI, como o LM Studio.

Criado por [@jurandifr](https://github.com/jurandifr) · [LinkedIn](https://www.linkedin.com/in/jurandifr/).

## Instalação pelo repositório do Jellyfin

O repositório inclui um `manifest.json` no formato usado pelo catálogo de plugins do Jellyfin. Depois de publicar este projeto em um repositório GitHub e criar a primeira release com uma tag `v*` (por exemplo, `v0.1.0`), a automação:

1. compila o plugin para Jellyfin 10.10;
2. cria o ZIP da extensão e publica-o na release do GitHub;
3. calcula o checksum e atualiza `manifest.json` na branch padrão.

No Jellyfin, abra **Painel > Plugins > Repositórios**, adicione a URL raw do arquivo `manifest.json` deste repositório e instale **Tradutor de legendas** pelo catálogo. A URL terá o formato:

`https://raw.githubusercontent.com/jurandifr/Jellyfin-SubtitleTranslator/main/manifest.json`

O repositório GitHub precisa estar público para que o Jellyfin consiga buscar o manifesto raw. Após publicar uma release com uma tag `v*`, o feed será atualizado com o pacote e checksum instaláveis. A URL acima já corresponde ao remoto configurado neste projeto.

## Configuração do LM Studio

1. No LM Studio, carregue um modelo com capacidade de instruções e inicie o servidor local com a API compatível com OpenAI.
2. No Jellyfin, abra **Painel > Plugins > Tradutor de legendas**.
3. Informe a URL base acessível pelo processo do servidor Jellyfin, geralmente `http://localhost:1234/v1`. O campo de modelo pode ficar vazio para usar o primeiro modelo carregado; também é possível informar um identificador manualmente.
4. Configure o idioma padrão como `pt` (português genérico) ou `pt-BR`/`pt_BR` (português do Brasil). `pt_BR` é normalizado para `pt-BR` antes de enviar o pedido ao LM Studio.

O texto das legendas é enviado ao LM Studio quando a legenda traduzida é selecionada. Se Jellyfin estiver em outra máquina ou em um contêiner, `localhost` aponta para o próprio ambiente do Jellyfin: configure o LM Studio para aceitar conexões de rede e use um endereço alcançável pelo servidor/contêiner. Verifique também o firewall.

## Legendas suportadas

- Arquivos externos `.srt` com nome correspondente ao vídeo, por exemplo `Filme.srt` ou `Episodio.en.srt`.
- Faixas de texto embutidas que o FFmpeg do Jellyfin consegue converter para SRT (por exemplo, SubRip, ASS/SSA, WebVTT e `mov_text`). FFmpeg e FFprobe são resolvidos a partir da configuração do próprio Jellyfin, sem caminhos específicos de Windows ou Linux.
- Os tempos e a estrutura dos cues são mantidos; o modelo só traduz o texto.

Legendas embutidas em formato de imagem, como PGS ou VobSub, não são traduzidas: elas precisam de OCR, que não faz parte deste plugin. O plugin foi preparado para Jellyfin 10.10.x, usando os pacotes da API 10.10.7 e .NET 8.

## Build local

```powershell
dotnet build Jellyfin.Plugin.SubtitleTranslator\Jellyfin.Plugin.SubtitleTranslator.csproj -c Release
```

Para criar e validar o ZIP de distribuição localmente:

```powershell
python tools\package_plugin.py --version 0.1.0.0 --owner local --assembly Jellyfin.Plugin.SubtitleTranslator\bin\Release\net8.0\Jellyfin.Plugin.SubtitleTranslator.dll --output artifacts\Jellyfin.Plugin.SubtitleTranslator_0.1.0.0.zip
```
