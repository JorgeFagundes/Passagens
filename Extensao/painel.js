import { enderecoDaBusca, lerOfertasNaAba } from "./latam.js";

const formulario = document.querySelector("#pesquisa");
const erro = document.querySelector("#erro");
const resultados = document.querySelector("#resultados");
const template = document.querySelector("#resultado");
const pesquisar = formulario.querySelector('button[type="submit"]');
const titulos = { reais: "Em reais", milhas: "Com milhas" };
const mensagens = {
  acesso: "A LATAM restringiu o acesso. Abra a aba para conferir a mensagem.",
  fora: "Abra novamente a lista de voos na LATAM para ler as tarifas.",
  mudou: "Os filtros na LATAM mudaram. Faça uma nova pesquisa neste painel.",
  modo: "A página está em outro modo de tarifa. Confira a opção de milhas na LATAM.",
  "sem-voos": "A LATAM informou que não encontrou voos para estes filtros.",
  fechada: "A aba da LATAM foi fechada. Pesquise novamente.",
  aguardando: "A leitura ainda não encontrou tarifas. Abra a aba, espere a lista e clique em Ler novamente.",
};

const hoje = new Date().toLocaleDateString("sv-SE");
formulario.elements.ida.min = hoje;
formulario.elements.volta.min = hoje;
if (hoje <= "2027-02-24") {
  formulario.elements.ida.value = "2027-02-24";
  formulario.elements.volta.value = "2027-03-03";
}

function mostrarResultado(cartao, resultado) {
  const status = cartao.querySelector(".status");
  const lista = cartao.querySelector(".ofertas");
  lista.replaceChildren();
  if (resultado.estado !== "pronto") {
    status.textContent = mensagens[resultado.estado];
    return;
  }

  status.textContent = "Por pessoa, a partir dos valores mostrados pela LATAM.";
  const trecho = document.createElement("h3");
  trecho.className = "trecho";
  const sentido = resultado.trecho === "ida" ? "Ida" : "Volta";
  const data = resultado.data.split("-").reverse().join("/");
  trecho.textContent = `${sentido} · ${data} · ${resultado.origem} → ${resultado.destino}`;
  lista.append(trecho);
  for (const oferta of resultado.ofertas) {
    const linha = document.createElement("div");
    linha.className = "oferta";
    const horario = document.createElement("span");
    horario.textContent = `${oferta.partida} → ${oferta.chegada}`;
    const preco = document.createElement("strong");
    preco.textContent = oferta.milhas
      ? `${oferta.milhas} milhas + R$ ${oferta.reais}`
      : `R$ ${oferta.reais}`;
    linha.append(horario, preco);
    lista.append(linha);
  }
}

async function lerAba(aba, pesquisa, modo) {
  let info;
  try {
    info = await chrome.tabs.get(aba);
  } catch {
    return { estado: "fechada" };
  }
  if (info.status === "loading") {
    return { estado: "aguardando" };
  }
  if (!info.url?.startsWith("https://www.latamairlines.com/br/pt/oferta-voos")) {
    return { estado: "fora" };
  }
  try {
    const [leitura] = await chrome.scripting.executeScript({
      target: { tabId: aba },
      func: lerOfertasNaAba,
      args: [pesquisa, modo],
    });
    return leitura?.result || { estado: "aguardando" };
  } catch {
    return { estado: "aguardando" };
  }
}

async function carregarTarifas(cartao, aba, pesquisa, modo, esperar) {
  const ler = cartao.querySelector(".ler");
  const status = cartao.querySelector(".status");
  ler.disabled = true;
  status.textContent = "Lendo a lista de voos na LATAM…";
  try {
    let resultado = await lerAba(aba, pesquisa, modo);
    if (esperar) {
      for (let tentativa = 0; tentativa < 14; tentativa += 1) {
        if (!["aguardando", "fora"].includes(resultado.estado)) {
          break;
        }
        await new Promise(resolve => setTimeout(resolve, 1500));
        resultado = await lerAba(aba, pesquisa, modo);
      }
    }
    mostrarResultado(cartao, resultado);
  } finally {
    ler.disabled = false;
  }
}

async function fazerBusca(pesquisa, modo) {
  const cartao = template.content.firstElementChild.cloneNode(true);
  const abrir = cartao.querySelector(".abrir-latam");
  const ler = cartao.querySelector(".ler");
  cartao.querySelector("h2").textContent = titulos[modo];
  cartao.querySelector(".status").textContent = "Abrindo a busca na LATAM…";
  resultados.append(cartao);

  let aba;
  try {
    aba = (await chrome.tabs.create({ url: enderecoDaBusca(pesquisa, modo), active: false })).id;
  } catch {
    cartao.querySelector(".status").textContent = "Não foi possível abrir a busca. Tente pesquisar novamente.";
    return;
  }
  abrir.disabled = false;
  abrir.addEventListener("click", async () => {
    try {
      await chrome.tabs.update(aba, { active: true });
    } catch {
      mostrarResultado(cartao, { estado: "fechada" });
    }
  });
  ler.addEventListener("click", () => carregarTarifas(cartao, aba, pesquisa, modo, false));
  await carregarTarifas(cartao, aba, pesquisa, modo, true);
}

formulario.addEventListener("submit", async (evento) => {
  evento.preventDefault();
  const dados = Object.fromEntries(new FormData(formulario));
  const pesquisa = {
    origem: dados.origem.toUpperCase(),
    destino: dados.destino.toUpperCase(),
    ida: dados.ida,
    volta: dados.volta,
    adultos: dados.adultos,
  };
  if (pesquisa.origem === pesquisa.destino || (pesquisa.volta && pesquisa.volta < pesquisa.ida)) {
    erro.textContent = pesquisa.origem === pesquisa.destino
      ? "Escolha aeroportos diferentes para origem e destino."
      : "Escolha uma data de volta igual ou posterior à ida.";
    erro.hidden = false;
    return;
  }
  erro.hidden = true;
  pesquisar.disabled = true;
  resultados.replaceChildren();
  resultados.hidden = false;
  const modos = dados.modo === "ambas" ? ["reais", "milhas"] : [dados.modo];
  try {
    await Promise.all(modos.map(modo => fazerBusca(pesquisa, modo)));
  } finally {
    pesquisar.disabled = false;
  }
});
