---
id: 001
title: Loja online de acessórios e peças para cães robôs
status: DRAFT
---
## Context
O repositório está vazio. O pedido é criar um petshop para cães robôs. Nesta primeira versão, o produto é uma loja online com catálogo de produtos (acessórios, baterias e peças), carrinho e pedido. O sistema é em Node.js com TypeScript, sem banco de dados: todos os dados ficam em memória e são reiniciados ao parar o servidor. Toda a interface e as mensagens para o cliente são em português (pt-BR).

## Approach
- Projeto Node.js + TypeScript com Express. Build com tsc para dist/, testes com o test runner nativo do Node (node:test).
- Módulos por domínio em src/: catalog/ (produtos em memória), cart/ (carrinho), orders/ (pedidos e checkout), e app.ts que monta as rotas.
- API JSON em /api/... O carrinho é identificado pelo cabeçalho X-Carrinho-Id, criado pela API.
- Interface web estática em public/ (HTML, CSS e JS puros), servida pelo próprio Express, em pt-BR.
- Valores monetários em centavos (inteiros). Testes usam fetch contra a app montada, sem servidor externo.
- Ordem: base do projeto, catálogo, carrinho, pedidos, interface web, README.

## Assumptions
- Express é a biblioteca HTTP. Next.js foi considerado desnecessário para uma primeira versão sem banco.
- Sem autenticação e sem pagamento real: o pedido é registrado com status recebido. Pagamento fica para versões futuras.
- Catálogo inicial é fixo (seed em código), com pelo menos 9 produtos em três categorias: acessórios, baterias e peças.
- Porta padrão 3000, configurável pela variável PORT.
- Sem painel administrativo nesta versão.

## Global Acceptance Criteria
1. O cliente vê o catálogo de produtos de cães robôs (acessórios, baterias e peças), com nome, preço, categoria e filtro por categoria.
2. O cliente adiciona, altera a quantidade e remove itens do carrinho, e vê o total em reais.
3. O cliente finaliza o pedido informando nome, e-mail e endereço, recebe um número de pedido e o estoque é baixado.
4. Os dados são mantidos apenas em memória, sem banco de dados.
5. npm run build e npm test passam, e npm start sobe o servidor.
6. Toda a interface e as mensagens de erro para o cliente estão em português (pt-BR).
