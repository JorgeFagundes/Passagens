# Passagens

O aplicativo para Windows compara viagens em reais e em milhas usando o período, a duração e a flexibilidade que você escolher.

## Instalar em outro computador

Envie o [instalador do Passagens](https://github.com/JorgeFagundes/Passagens/releases/latest) para um PC com Windows 10 ou 11 x64 e execute-o. Depois, abra **Passagens** pelo menu Iniciar. A instalação é feita no perfil do Windows de quem executa o arquivo.

O programa usa o .NET Framework 4.8 e o Microsoft Edge WebView2. O instalador prepara o WebView2 pela internet quando ele ainda não está presente. Python e IDE são dispensáveis. O pacote inclui apenas os componentes do programa e do instalador.

## Busca flexível

1. Abra [**Passagens_LATAM_Flexivel_0.4.8.exe**](https://github.com/JorgeFagundes/Passagens/releases/latest).
2. Escolha a origem e o destino pelo nome da cidade, aeroporto ou sigla. Use **⇄** para trocar origem e destino. A opção **Todos os aeroportos** do Rio de Janeiro inclui Galeão e Santos Dumont.
3. Preencha **De**, **Até**, **Dias**, **Flexibilidade** e **Adultos**. A duração conta a ida e a volta. Em 1 a 10 de outubro, com 5 dias ± 1, há 18 pares possíveis, incluindo ida no dia 1 e volta no dia 4.
4. Em **Opções**, escolha de 5 a 30 resultados por modalidade. O padrão é 10. Escolha a tarifa e clique em **Pesquisar viagens**. As duas modalidades rodam em paralelo quando você seleciona **Google Voos + milhas**.

**Reais · Google Voos** consulta a página pública em segundo plano usando o cURL do Windows, sem login ou chave de API. A busca verifica a primeira resposta e faz até três consultas de ida e volta simultâneas. Se o Google retornar um erro temporário, o app segue em série com os pares novos e depois faz uma nova tentativa para cada par afetado. Em caso de erro interno na consulta direta, o app tenta carregar a mesma pesquisa em segundo plano pelo navegador integrado, usando o Microsoft Edge WebView2. Quando esse caminho funciona, os demais pares usam o navegador integrado. O filtro **Escalas** é aplicado tanto à ida quanto à volta. A tabela reúne as menores cotações de até cinco combinações de voos por par de datas e respeita o limite escolhido em Opções. A coluna **Preço total** traz o valor de ida e volta para todos os adultos informados. O app seleciona a ida para consultar a volta das melhores opções exibidas e usa o preço total da combinação encontrada. Se o preço mudar, a ordem dos resultados é atualizada. Os pares que continuarem com erro aparecem no resumo da busca. Em caso de limitação de acesso do Google, o app interrompe as consultas e conserva as cotações obtidas. As colunas **Ida** e **Volta** mostram horário de partida, companhia, escalas e duração de cada trecho. Clique no cabeçalho dessas colunas para ordenar pelo tempo de voo, ou em **Dias** para ordenar pela duração da viagem. Se a volta estiver a confirmar, use **Detalhar volta** para repetir a consulta. A coluna **Bagagem incluída** usa o resumo dos voos selecionados e as condições da oferta de mesmo preço nas opções de reserva, quando disponíveis. ✓ indica bagagem incluída nos dois trechos, × indica bagagem fora da tarifa nos dois, ↔ indica franquias diferentes e – indica informação incompleta. Passe o mouse para conferir a franquia por trecho. Quando o Google mostra um total no resumo, o app atualiza o preço e a ordem da tabela. Quando o preço está oculto, o app mantém o valor da busca e indica isso ao passar o mouse sobre o preço. Use **Ver no Google Voos** para conferir os voos e o preço atualizado. Se a tabela estiver vazia, o botão abre a rota com o primeiro par de datas que corresponde à duração escolhida. A cobertura é indicada pelos pares com preço e pelo total de pares pesquisáveis no período.

**Milhas · LATAM** usa a sessão da LATAM Pass. Clique em **Entrar na LATAM** para entrar na conta e em **Voltar à pesquisa** depois do login. O app reaproveita preços por dia para montar outras combinações. **Na LATAM** indica cotação lida em conjunto. **Estimativa** indica uma combinação montada a partir de cotações diferentes. **Reais · LATAM** continua disponível para buscar em dinheiro diretamente na companhia.

**Parar** interrompe o lote e preserva as cotações exibidas. No Google Voos, as requisições em andamento têm tempo limite de 18 segundos. Se o site exigir verificação de tráfego, o app encerra a busca em reais. Em períodos maiores, a cobertura e o tempo dependem do número de combinações e das respostas do site.

O catálogo de aeroportos usa os [dados abertos do OurAirports](https://github.com/davidmegginson/ourairports-data). O arquivo `.dados/ultima_pesquisa.csv` registra a origem, o destino, as datas, a fonte e o estado das consultas. A LATAM Pass usa o Microsoft Edge WebView2 Runtime.

### Datas fixas

1. Abra [**Passagens_LATAM_0.2.1.exe**](https://github.com/JorgeFagundes/Passagens/releases). O executável para Windows de 64 bits usa o Microsoft Edge WebView2 Runtime.
2. Para consultar com sua conta, clique em **Entrar na LATAM** e faça o login na página da companhia dentro do app. As abas em reais e com milhas compartilham essa sessão. O WebView2 mantém o perfil na pasta `.dados` ao lado do executável.
3. Volte à aba **Pesquisa**, informe os códigos dos aeroportos, datas, adultos e modalidade, e clique em **Pesquisar passagens**. Desmarque a caixa ao lado da data de volta para consultar somente ida. O aplicativo consulta em cabine econômica.
4. Para ver a volta de uma busca de ida e volta, selecione a ida na aba correspondente da LATAM. Depois volte à aba **Pesquisa** e use **Ler preços novamente**. O total da viagem aparece no site depois da seleção das tarifas.

Se a LATAM restringir o acesso no aplicativo, clique em **Abrir buscas no navegador** para ver as tarifas no navegador padrão. Para ler os preços da sessão desse navegador em um painel, use a extensão abaixo.

## Usar pela extensão no navegador

1. Abra `chrome://extensions` no Chrome ou `edge://extensions` no Edge.
2. Ative **Modo do desenvolvedor** e clique em **Carregar sem compactação** ou **Carregar descompactado**.
3. Selecione a pasta `Extensao` deste projeto.
4. Clique em **Passagens · LATAM** pelo menu de extensões do navegador.

### Pesquisar pela extensão

1. Informe os aeroportos pelos códigos de três letras, as datas e a quantidade de adultos. A cabine é econômica. Deixe a volta em branco para consultar somente ida.
2. Escolha os modos de tarifa e clique em **Pesquisar passagens**. O painel abre as consultas oficiais da LATAM em abas do navegador e lê os preços exibidos.
3. Para pesquisar a volta, abra a aba com **Ver na LATAM** e selecione a ida no site. Quando a LATAM exibir os voos de volta, retorne ao painel e clique em **Ler novamente** no modo correspondente. Confira a seleção e o total da viagem diretamente na LATAM.

A extensão utiliza a sessão que o site já tem nesse navegador. Se a LATAM pedir login, entre na página da companhia. A extensão usa apenas os horários e os preços exibidos na lista de voos. Se a lista demorar a carregar, abra a aba da LATAM, aguarde e use **Ler novamente**.
