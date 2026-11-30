const paginaOfertas = "https://www.latamairlines.com/br/pt/oferta-voos";

export function enderecoDaBusca({ origem, destino, ida, volta, adultos }, modo) {
  const url = new URL(paginaOfertas);
  url.search = new URLSearchParams({
    origin: origem,
    destination: destino,
    outbound: `${ida}T00:00:00.000Z`,
    inbound: volta ? `${volta}T00:00:00.000Z` : "null",
    adt: adultos,
    chd: "0",
    inf: "0",
    trip: volta ? "RT" : "OW",
    cabin: "Economy",
    sort: "PRICE,asc",
    redemption: String(modo === "milhas"),
  });
  return url.href;
}

// O navegador executa esta função isoladamente na aba de resultados.
// Somente as tarifas e os horários reconstruídos retornam ao painel.
export function lerOfertasNaAba(pesquisa, modo) {
  if (location.origin !== "https://www.latamairlines.com" ||
      !/^\/br\/pt\/oferta-voos\/?$/u.test(location.pathname)) {
    return { estado: "fora" };
  }
  const texto = document.body.innerText.normalize("NFC").slice(0, 180_000);
  if (/access denied|por raz[õo]es de seguran[çc]a.{0,80}acesso/iu.test(document.title + "\n" + texto)) {
    return { estado: "acesso" };
  }
  const filtros = new URLSearchParams(location.search);
  const dataDaVolta = (filtros.get("inbound") || "").slice(0, 10);
  if (filtros.get("origin") !== pesquisa.origem ||
      filtros.get("destination") !== pesquisa.destino ||
      filtros.get("outbound")?.slice(0, 10) !== pesquisa.ida ||
      (dataDaVolta === "null" ? "" : dataDaVolta) !== pesquisa.volta ||
      filtros.get("adt") !== pesquisa.adultos ||
      filtros.get("chd") !== "0" || filtros.get("inf") !== "0" ||
      filtros.get("cabin") !== "Economy") {
    return { estado: "mudou" };
  }
  if (filtros.get("redemption") !== String(modo === "milhas")) {
    return { estado: "modo" };
  }
  const indisponivel = /não encontramos (?:nenhum |nenhuma )?(?:voo|opções)|(?:não (?:há|temos)|nenhum) voos? disponíve(?:l|is)/iu;

  const titulos = [...texto.matchAll(/^[ \t]*(?:escolha|selecione)\s+(?:um|seu|o)\s+voo\s+de\s+(ida|volta)[ \t]*$/gimu)];
  const titulo = titulos.at(-1);
  if (!titulo) {
    return { estado: indisponivel.test(texto) ? "sem-voos" : "aguardando" };
  }
  const trecho = titulo[1].toLowerCase();
  const origem = trecho === "ida" ? pesquisa.origem : pesquisa.destino;
  const destino = trecho === "ida" ? pesquisa.destino : pesquisa.origem;
  const lista = texto.slice(titulo.index + titulo[0].length);
  const rotulos = [...lista.matchAll(/por\s+pessoa(?:\s+a\s+partir\s+de)?/giu)];
  const horario = /\b((?:[01]?\d|2[0-3]):[0-5]\d)\s*(?:\+\s*(\d+)\s*)?([A-Z]{3})\b/gu;
  const ofertas = [];
  const vistos = new Set();
  let inicio = 0;
  let outroModo = false;

  function valorNoBloco(bloco) {
    const moeda = [...bloco.matchAll(/(?:BRL|R\$)\s*([\d.]{1,14},\d{2})(?!\d)/giu)].at(-1);
    if (!moeda) return null;
    const milhas = [...bloco.slice(0, moeda.index).matchAll(/([\d.]{1,14})\s+milhas\b/giu)].at(-1)?.[1];
    if (Boolean(milhas) !== (modo === "milhas")) {
      outroModo = true;
      return null;
    }
    return { reais: moeda[1], milhas: milhas || null };
  }

  function adicionar(partida, chegada, bloco) {
    const preco = valorNoBloco(bloco);
    if (!preco) return;
    const oferta = {
      partida: partida[1].padStart(5, "0"), chegada: chegada[1].padStart(5, "0"),
      diasAteChegada: Number(chegada[2] || 0), ...preco,
    };
    const chave = JSON.stringify(oferta);
    if (!vistos.has(chave)) {
      vistos.add(chave);
      ofertas.push(oferta);
    }
  }
  function lerIdaSelecionada() {
    if (trecho !== "volta" || !pesquisa.volta) return null;
    const antesDaVolta = texto.slice(0, titulo.index);
    const comeco = antesDaVolta.search(/resumo (?:de sua|da sua|da) viagem/iu);
    if (comeco < 0) return null;
    const resumo = antesDaVolta.slice(comeco);
    // Leia o rótulo do preço visível. A descrição falada do voo também usa
    // "preço por passageiro", com um valor separado e formatação diferente.
    const precos = [...resumo.matchAll(/^[ \t]*preço[ \t]+por[ \t]+(?:passageiro|pessoa)[ \t]*$/gimu)];
    if (precos.length !== 1) return null;
    const marca = precos[0];
    const valores = resumo.slice(marca.index + marca[0].length, marca.index + marca[0].length + 250)
      .split(/alterar sua seleção|consulte as condições|inclui taxas/iu, 1)[0];
    const horarios = [...resumo.slice(0, marca.index).matchAll(horario)];
    const ida = horarios.findIndex((item, i) => item[3] === pesquisa.origem && horarios[i + 1]?.[3] === pesquisa.destino);
    const preco = valorNoBloco(valores);
    if (ida < 0 || !preco) return null;
    return {
      partida: horarios[ida][1].padStart(5, "0"), chegada: horarios[ida + 1][1].padStart(5, "0"),
      diasAteChegada: Number(horarios[ida + 1][2] || 0), ...preco,
    };
  }

  // Lê os horários e preços dentro do próprio cartão. O texto geral da página
  // pode repetir valores em banners ou na descrição para leitores de tela.
  for (const cartao of document.querySelectorAll('[data-testid^="wrapper-card-header-"][role="button"]')) {
    if (!cartao.getClientRects().length) continue;
    const codigo = cartao.getAttribute("data-testid").split("-").at(-1);
    if (!/^\d+$/u.test(codigo)) continue;
    const campo = nome => cartao.querySelector(`[data-testid="flight-info-${codigo}-${nome}"]`)?.innerText;
    const saida = [...(campo("origin") || "").matchAll(horario)].find(h => h[3] === origem);
    const chegada = [...(campo("destination") || "").matchAll(horario)].find(h => h[3] === destino);
    const preco = campo("amount");
    if (saida && chegada && preco) adicionar(saida, chegada, preco);
  }
  for (const [indice, rotulo] of rotulos.entries()) {
    const escala = lista.slice(inicio, rotulo.index);
    inicio = rotulo.index + rotulo[0].length;
    // A LATAM pode repetir o valor com uma descrição para leitores de tela
    // antes de mostrar o preço em BRL. Mantenha a leitura no bloco da oferta.
    const limite = Math.min(inicio + 280, rotulos[indice + 1]?.index ?? lista.length);
    const bloco = lista.slice(inicio, limite)
      .split(/inclui taxas|operado pela|ver opções de tarifa|(?:\r?\n)[ \t]*\d{1,2}:\d{2}\b/iu, 1)[0];
    const horarios = [...escala.matchAll(horario)];
    const pares = horarios.flatMap((partida, posicao) => {
      const chegada = horarios[posicao + 1];
      return partida[3] === origem && chegada?.[3] === destino
        ? [{ partida, chegada }]
        : [];
    });
    if (pares.length !== 1) {
      continue;
    }
    const { partida, chegada } = pares[0];
    adicionar(partida, chegada, bloco);
  }
  if (ofertas.length) {
    const data = trecho === "ida" ? pesquisa.ida : pesquisa.volta;
    return { estado: "pronto", trecho, origem, destino, data, ofertas, idaSelecionada: lerIdaSelecionada() };
  }
  if (outroModo) {
    return { estado: "modo" };
  }
  if (indisponivel.test(lista)) {
    return { estado: "sem-voos" };
  }
  return { estado: "aguardando" };
}
