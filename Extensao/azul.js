// Ponte com o aplicativo Passagens para consultar a Azul no navegador do usuário.
// O app abre http://127.0.0.1:<porta>/passagens/azul?t=<token>. Esta extensão fecha essa aba,
// faz as buscas pedidas pelo app numa janela minimizada e devolve o texto exibido pela Azul.
const paginaDaAzul = "https://www.voeazul.com.br/br/pt/home/selecao-voo";
const caminhoDaPonte = "/passagens/azul";
const pausaEntreBuscas = 1200;
const abasIniciais = new Set();

chrome.tabs.onUpdated.addListener((abaId, mudanca, aba) => {
  if (abasIniciais.has(abaId)) return;
  const ponte = lerPonte(aba.url);
  if (!ponte) return;
  abasIniciais.add(abaId);
  assumir(aba, ponte).finally(() => abasIniciais.delete(abaId));
});

async function assumir(abaInicial, ponte) {
  let janela;
  try {
    janela = await chrome.windows.create({ url: "about:blank", state: "minimized", focused: false });
  } catch {
    // Sem a janela minimizada, a busca segue na própria aba aberta pelo app.
    await conduzir(abaInicial.id, ponte);
    return;
  }
  await fecharAbaInicial(abaInicial);
  try {
    await conduzir(janela.tabs[0].id, ponte);
  } finally {
    await chrome.windows.remove(janela.id).catch(() => {});
  }
}

// Fecha a aba aberta pelo app e devolve o foco à aba usada por último nessa janela.
async function fecharAbaInicial(aba) {
  try {
    const outras = (await chrome.tabs.query({ windowId: aba.windowId })).filter(outra => outra.id !== aba.id);
    if (outras.length) {
      const anterior = outras.reduce((maisRecente, outra) =>
        (outra.lastAccessed || 0) > (maisRecente.lastAccessed || 0) ? outra : maisRecente);
      await chrome.tabs.update(anterior.id, { active: true });
    }
    await chrome.tabs.remove(aba.id);
  } catch {
    // A aba já foi fechada.
  }
}

function lerPonte(endereco) {
  let url;
  try {
    url = new URL(endereco || "");
  } catch {
    return null;
  }
  const token = url.searchParams.get("t") || "";
  if (url.protocol !== "http:" || url.hostname !== "127.0.0.1" || !url.port ||
      url.pathname !== caminhoDaPonte || !/^[0-9a-f]{32}$/u.test(token)) {
    return null;
  }
  return { base: `${url.origin}${caminhoDaPonte}`, token };
}

function ehBuscaDaAzul(endereco) {
  try {
    const url = new URL(endereco);
    return url.origin + url.pathname.replace(/\/$/u, "") === paginaDaAzul;
  } catch {
    return false;
  }
}

const esperar = ms => new Promise(resolve => setTimeout(resolve, ms));

async function conduzir(abaId, { base, token }) {
  const chamar = async (acao, corpo = {}) => {
    const resposta = await fetch(`${base}/${acao}?t=${token}`, {
      method: "POST",
      // text/plain evita a verificação prévia de CORS; o app lê o JSON do corpo.
      headers: { "Content-Type": "text/plain;charset=UTF-8" },
      body: JSON.stringify(corpo),
      cache: "no-store",
    });
    if (!resposta.ok) throw new Error(`Passagens respondeu ${resposta.status}`);
    return resposta.json();
  };

  try {
    let primeira = true;
    for (;;) {
      const pedido = await chamar("proximo");
      if (pedido.Fim) return;
      if (!pedido.Url) continue;
      if (!ehBuscaDaAzul(pedido.Url)) {
        await chamar("leitura", { Id: pedido.Id, Erro: "endereco" });
        continue;
      }
      if (!primeira) await esperar(pausaEntreBuscas);
      primeira = false;
      try {
        await navegar(abaId, pedido.Url);
      } catch (erro) {
        await chamar("leitura", { Id: pedido.Id, Erro: erro.message === "fechada" ? "fechada" : "navegacao" });
        if (erro.message === "fechada") return;
        continue;
      }
      for (;;) {
        const leitura = await lerAba(abaId);
        const { Continuar } = await chamar("leitura", { Id: pedido.Id, ...leitura });
        if (leitura.Erro === "fechada") return;
        if (!Continuar) break;
        await esperar(400);
      }
    }
  } catch {
    // O app encerrou a busca ou fechou a porta local.
  }
}

function navegar(abaId, endereco) {
  return new Promise((resolve, reject) => {
    let carregando = false;
    const encerrar = () => {
      clearTimeout(limite);
      chrome.tabs.onUpdated.removeListener(acompanhar);
      chrome.tabs.onRemoved.removeListener(fechou);
    };
    const limite = setTimeout(() => {
      encerrar();
      reject(new Error("tempo"));
    }, 25_000);
    const acompanhar = (id, mudanca) => {
      if (id !== abaId) return;
      if (mudanca.status === "loading") carregando = true;
      if (mudanca.status === "complete" && carregando) {
        encerrar();
        resolve();
      }
    };
    const fechou = id => {
      if (id !== abaId) return;
      encerrar();
      reject(new Error("fechada"));
    };
    chrome.tabs.onUpdated.addListener(acompanhar);
    chrome.tabs.onRemoved.addListener(fechou);
    chrome.tabs.update(abaId, { url: endereco }).catch(() => {
      encerrar();
      reject(new Error("fechada"));
    });
  });
}

async function lerAba(abaId) {
  try {
    await chrome.tabs.get(abaId);
  } catch {
    return { Erro: "fechada" };
  }
  try {
    const [leitura] = await chrome.scripting.executeScript({
      target: { tabId: abaId },
      func: lerPaginaDaAzul,
    });
    return leitura?.result || {};
  } catch {
    // A página ainda está carregando ou foi recarregada pela própria Azul.
    return {};
  }
}

// Executada isoladamente na aba da Azul. Devolve o texto visível e o texto de cada cartão de voo,
// com os preços riscados ("Desconto ao titular") separados para o app usar o valor com desconto.
function lerPaginaDaAzul() {
  const corpo = document.body;
  if (location.origin !== "https://www.voeazul.com.br" || !corpo) return { Url: location.href };
  const texto = corpo.innerText.normalize("NFC");
  // Cada voo traz uma vez "Ver detalhes" e, conforme o tamanho da janela, "Ver tarifas".
  // Podem ser botões, links ou outros elementos clicáveis: vale o elemento mais interno com o rótulo.
  const rotuloDeVoo = /^(?:ver|selecionar)\s+(?:tarifas?|detalhes)$/iu;
  const rotulo = elemento => elemento instanceof HTMLElement && elemento.textContent.length <= 40
    ? elemento.innerText.trim().toLowerCase() : "";
  const ancoras = [...corpo.querySelectorAll("*")].filter(elemento =>
    rotuloDeVoo.test(rotulo(elemento)) && elemento.getClientRects().length &&
    ![...elemento.children].some(filho => rotuloDeVoo.test(rotulo(filho))));
  // O cartão é o maior bloco em volta do rótulo que não chega ao rótulo igual de outro voo.
  const blocos = new Set();
  for (const ancora of ancoras) {
    const mesmoRotulo = ancoras.filter(outra => outra !== ancora && rotulo(outra) === rotulo(ancora));
    let cartao = null;
    for (let bloco = ancora.parentElement; bloco && bloco !== corpo; bloco = bloco.parentElement) {
      if (mesmoRotulo.some(outra => bloco.contains(outra))) break;
      const conteudo = bloco.innerText || "";
      if (conteudo.length > 1600) break;
      if ((conteudo.match(/\b\d{2}:\d{2}\b/gu) || []).length >= 2 && /\d\s*(?:pontos|pts)\b/iu.test(conteudo)) cartao = bloco;
    }
    if (cartao) blocos.add(cartao);
  }
  // Um rótulo que só aparece num voo pode abraçar vários; fica o bloco mais interno.
  const cartoes = [...blocos].filter(bloco => ![...blocos].some(outro => outro !== bloco && bloco.contains(outro)))
    .map(bloco => {
      const riscados = [];
      for (const elemento of bloco.querySelectorAll("*")) {
        if (riscados.some(riscado => riscado.contains(elemento))) continue;
        const linha = getComputedStyle(elemento).textDecorationLine || "";
        if (linha.includes("line-through") || /^(?:S|DEL|STRIKE)$/u.test(elemento.tagName)) riscados.push(elemento);
      }
      return {
        Texto: bloco.innerText.normalize("NFC"),
        Riscados: riscados.map(elemento => (elemento.innerText ?? elemento.textContent).normalize("NFC").trim()).filter(Boolean),
      };
    });
  return { Url: location.href, Texto: texto.slice(0, 100_000), Cartoes: cartoes };
}
