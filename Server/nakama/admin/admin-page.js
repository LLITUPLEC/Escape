import {AdminSession, AdminError, describeError, el, setNotice} from "./admin-client.js";

const $ = id => document.getElementById(id);
const section = document.body.dataset.adminSection;
const number = new Intl.NumberFormat("ru-RU");
const moscowDate = new Intl.DateTimeFormat("ru-RU", {timeZone: "Europe/Moscow", year: "numeric", month: "2-digit", day: "2-digit"});
const moscowDateTime = new Intl.DateTimeFormat("ru-RU", {timeZone: "Europe/Moscow", dateStyle: "medium", timeStyle: "medium"});
let page = 1;
let reader;
let loadedDate = "";
let catalog;
let prize;
let prizeRows = [];
let attachmentId = 0;
let confirmation;
const pendingPrizes = new Map();

const session = new AdminSession(section, {open: () => {
    if (section !== "home") load(1);
}, close: clear});

function timestamp(raw) {
    const date = typeof raw === "string" && new Date(raw);
    if (!date || Number.isNaN(date.valueOf())) return el("span", "muted", "—");
    const time = el("time", "", moscowDateTime.format(date));
    time.dateTime = date.toISOString();
    return time;
}

function emptyArray(value) {
    if (Array.isArray(value)) return value;
    if (value && typeof value === "object" && !Object.keys(value).length) return [];
    throw new AdminError("invalid_response");
}

function cell(content, role) {
    const node = el("td");
    if (role) node.setAttribute("role", "cell");
    if (typeof content === "string") node.textContent = content || "—";
    else node.append(content);
    return node;
}

function logRow(entry) {
    const row = el("tr");
    row.append(cell(timestamp(entry.entered_at)), cell(entry.nickname || "—"), cell(entry.email || "—"));
    return row;
}

function playerName(player) {
    return player.nickname || player.login || player.email || player.id;
}

function playerRow(player) {
    const name = playerName(player);
    const identity = el("div");
    identity.append(el("strong", "player-primary", name));
    for (const detail of new Set([player.login, player.email])) {
        if (detail && detail !== name) identity.append(el("span", "player-secondary", detail));
    }
    const presence = player.banned ? el("span", "presence banned", "Забанен")
        : player.online ? el("span", "presence online", "Онлайн") : el("span", "presence", "Офлайн");
    const actions = el("div", "player-actions");
    const grant = el("button", "grant", "Выдать приз");
    const ban = el("button", "quiet", "Забанить");
    const remove = el("button", "danger quiet", "Удалить аккаунт");
    grant.addEventListener("click", () => openPrize(player));
    ban.addEventListener("click", () => openConfirmation(player, "ban"));
    remove.addEventListener("click", () => openConfirmation(player, "delete"));
    actions.append(grant);
    if (!player.banned) actions.append(ban);
    actions.append(remove);
    const row = el("tr");
    row.setAttribute("role", "row");
    row.append(cell(identity, true), cell(presence, true), cell(timestamp(player.created_at), true), cell(actions, true));
    return row;
}

function displayMetrics(data) {
    $("new-accounts-day").textContent = data ? number.format(data.new_accounts_day) : "—";
    $("new-accounts-total").textContent = data ? number.format(data.new_accounts_total) : "—";
    $("game-entries-day").textContent = data ? number.format(data.game_entries_day) : "—";
}

function clear() {
    reader?.abort();
    page = 1;
    loadedDate = "";
    if (section === "home") return;
    $("rows").replaceChildren();
    $("results").hidden = true;
    $("pagination").hidden = true;
    $("results-count").textContent = "";
    if (section === "log") displayMetrics();
    else {
        closePrize();
        closeConfirmation();
        catalog = null;
        pendingPrizes.clear();
        $("player-query").value = "";
        $("player-status").value = "all";
        setNotice($("player-feedback"));
    }
}

async function load(requestedPage) {
    if (!session.username) return;
    reader?.abort();
    const request = new AbortController();
    reader = request;
    const logs = section === "log";
    const filters = logs ? {date: $("log-date").value} : {status: $("player-status").value, query: $("player-query").value.trim()};
    if (logs && filters.date !== loadedDate) displayMetrics();
    setNotice($("list-status"), "Загрузка…");
    $("results").hidden = true;
    $("results-count").textContent = "";
    $("pagination").hidden = true;
    try {
        const data = await session.data({action: logs ? "logs" : "players", page: requestedPage, ...filters}, request.signal);
        if (reader !== request) return;
        const total = logs ? data.total_entries : data.total;
        const size = data.page_size;
        page = data.page;
        if (!Number.isInteger(page) || page < 1 || !Number.isInteger(size) || size < 1 || !Number.isInteger(total) || total < 0) {
            throw new AdminError("invalid_response");
        }
        const pages = Math.max(1, Math.ceil(total / size));
        if (page > pages) {
            await load(pages);
            return;
        }
        if (logs) {
            displayMetrics(data);
            loadedDate = filters.date;
        }
        const rows = emptyArray(logs ? data.entries : data.players);
        $("rows").replaceChildren(...rows.map(logs ? logRow : playerRow));
        $("results-count").textContent = (logs ? "Записей · " : "Игроков · ") + number.format(total);
        $("results").hidden = rows.length === 0;
        setNotice($("list-status"), rows.length ? "" : logs ? "За выбранный день входов нет." : "Игроки не найдены.");
        $("pagination").hidden = pages === 1;
        $("page-indicator").textContent = `Страница ${number.format(page)} из ${number.format(pages)}`;
        $("prev").disabled = page <= 1;
        $("next").disabled = page >= pages;
    } catch (error) {
        if (reader === request && session.username && !request.signal.aborted) setNotice($("list-status"), describeError(error), "error");
    }
}

function controlLabel(text, input, id) {
    const field = el("div");
    const label = el("label", "", text);
    label.htmlFor = input.id = id;
    field.append(label, input);
    return field;
}

function refreshOptions(attachment) {
    const choices = catalog[attachment.type.value];
    attachment.amount.max = attachment.type.value === "resource" ? "999999" : "9999";
    attachment.item.replaceChildren(el("option", "", "Выберите из каталога"));
    attachment.item.firstChild.value = "";
    for (const {id, name} of choices) {
        const option = el("option", "", name || id);
        option.value = id;
        attachment.item.append(option);
    }
}

function addAttachment() {
    const node = el("div", "attachment-row");
    const type = el("select");
    for (const [id, label] of [["resource", "Ресурс"], ["item", "Предмет"]]) {
        if (!catalog[id].length) continue;
        const option = el("option", "", label);
        option.value = id;
        type.append(option);
    }
    const item = el("select");
    item.required = true;
    const amount = el("input");
    amount.type = "number";
    amount.inputMode = "numeric";
    amount.min = "1";
    amount.step = "1";
    amount.value = "1";
    amount.required = true;
    const remove = el("button", "quiet", "Убрать");
    remove.type = "button";
    const attachment = {node, type, item, amount, remove};
    type.addEventListener("change", () => refreshOptions(attachment));
    remove.addEventListener("click", () => {
        prizeRows = prizeRows.filter(row => row !== attachment);
        node.remove();
        renderPrizeControls();
        $("add-attachment").focus();
    });
    const id = ++attachmentId;
    node.append(controlLabel("Тип", type, `prize-type-${id}`), controlLabel("Приз", item, `prize-item-${id}`),
        controlLabel("Количество", amount, `prize-amount-${id}`), remove);
    $("prize-attachments").append(node);
    prizeRows.push(attachment);
    refreshOptions(attachment);
    renderPrizeControls();
    return item;
}

function renderPrizeControls() {
    const busy = !!prize?.busy;
    $("add-attachment").hidden = !prizeRows.length;
    $("add-attachment").disabled = busy || prizeRows.length >= 20;
    $("send-prize").disabled = busy || !prizeRows.length;
    $("prize-dialog").querySelector("[data-close-dialog]").disabled = busy;
    for (const attachment of prizeRows) {
        attachment.type.disabled = attachment.item.disabled = attachment.amount.disabled = busy;
        attachment.remove.disabled = busy || prizeRows.length === 1;
    }
}

function closePrize() {
    if ($("prize-dialog").open) $("prize-dialog").close();
    prize = null;
    prizeRows = [];
    $("prize-attachments").replaceChildren();
    $("prize-recipient").textContent = "";
    setNotice($("prize-message"));
    renderPrizeControls();
}

async function openPrize(player) {
    const intent = {player, busy: false};
    prize = intent;
    $("prize-recipient").textContent = `Получатель · ${playerName(player)}. Приз придёт на игровую почту.`;
    setNotice($("prize-message"), catalog ? "" : "Загружаем каталог…");
    $("prize-dialog").showModal();
    try {
        if (!catalog) {
            const data = await session.data({action: "catalog"});
            catalog = {resource: emptyArray(data.resources), item: emptyArray(data.items)};
        }
        if (prize !== intent) return;
        if (!catalog.resource.length && !catalog.item.length) {
            setNotice($("prize-message"), "В каталоге пока нет призов.");
            return;
        }
        setNotice($("prize-message"));
        addAttachment().focus();
    } catch (error) {
        if (prize === intent) setNotice($("prize-message"), describeError(error), "error");
    }
}

async function sendPrize(event) {
    event.preventDefault();
    const intent = prize;
    if (!intent || intent.busy || !prizeRows.length) return;
    const attachments = prizeRows.map(({type, item, amount}) => ({type: type.value, id: item.value, amount: amount.valueAsNumber}));
    const keys = attachments.map(value => `${value.type}/${value.id}`);
    if (new Set(keys).size < keys.length) {
        setNotice($("prize-message"), "Укажите каждый приз один раз и задайте нужное количество.", "error");
        return;
    }
    const user_id = intent.player.id;
    attachments.sort((a, b) => `${a.type}/${a.id}`.localeCompare(`${b.type}/${b.id}`));
    const fingerprint = JSON.stringify([user_id, attachments]);
    const request_id = pendingPrizes.get(fingerprint) || crypto.randomUUID();
    pendingPrizes.set(fingerprint, request_id);
    intent.busy = true;
    renderPrizeControls();
    setNotice($("prize-message"), "Отправляем приз…");
    try {
        await session.data({action: "grant", user_id, request_id, attachments});
        pendingPrizes.delete(fingerprint);
        if (prize !== intent) return;
        closePrize();
        setNotice($("player-feedback"), `Приз отправлен на игровую почту · ${playerName(intent.player)}.`, "success");
    } catch (error) {
        if (prize !== intent) return;
        if (error.code === "unknown_item") {
            catalog = null;
            closePrize();
            setNotice($("player-feedback"), describeError(error), "error");
        } else setNotice($("prize-message"), describeError(error), "error");
    } finally {
        intent.busy = false;
        renderPrizeControls();
    }
}

function openConfirmation(player, action) {
    confirmation = {player, action, busy: false};
    const title = action === "ban" ? "Забанить" : "Удалить аккаунт";
    $("confirm-title").textContent = title;
    $("confirm-action").textContent = title;
    const name = playerName(player);
    const details = {
        ban: `${name} потеряет доступ к игре. Блокировка бессрочная.`,
        delete: `Аккаунт ${name} и связанные с ним данные будут удалены. Действие необратимо.`,
    };
    $("confirm-detail").textContent = details[action];
    $("confirm-dialog").showModal();
}

function closeConfirmation() {
    if ($("confirm-dialog").open) $("confirm-dialog").close();
    confirmation = null;
    $("confirm-detail").textContent = "";
    $("confirm-action").disabled = false;
    $("confirm-dialog").querySelector("[data-close-dialog]").disabled = false;
    setNotice($("confirm-message"));
}

async function confirmAction(event) {
    event.preventDefault();
    const intent = confirmation;
    if (!intent || intent.busy) return;
    const {action, player} = intent;
    const cancel = $("confirm-dialog").querySelector("[data-close-dialog]");
    intent.busy = true;
    $("confirm-action").disabled = cancel.disabled = true;
    setNotice($("confirm-message"), "Выполняем действие…");
    try {
        await session.data({action, user_id: player.id});
        if (confirmation !== intent) return;
        closeConfirmation();
        const results = {ban: "Игрок заблокирован", delete: "Аккаунт удалён"};
        const result = results[action];
        setNotice($("player-feedback"), `${result} · ${playerName(player)}.`, "success");
        await load(page);
    } catch (error) {
        if (confirmation === intent) setNotice($("confirm-message"), describeError(error), "error");
    } finally {
        if (confirmation === intent) {
            intent.busy = false;
            $("confirm-action").disabled = cancel.disabled = false;
        }
    }
}

if (section !== "home") {
    $("prev").addEventListener("click", () => load(page - 1));
    $("next").addEventListener("click", () => load(page + 1));
    const form = $(section === "log" ? "log-filters" : "player-filters");
    form.addEventListener("submit", event => {
        event.preventDefault();
        load(1);
    });
}

if (section === "log") {
    const day = $("log-date");
    const parts = Object.fromEntries(moscowDate.formatToParts(new Date()).map(({type, value}) => [type, value]));
    day.value = day.max = `${parts.year}-${parts.month}-${parts.day}`;
    day.addEventListener("change", () => {
        if (day.validity.valid) load(1);
    });
}

if (section === "players") {
    $("player-status").addEventListener("change", () => load(1));
    $("refresh-players").addEventListener("click", () => load(page));
    $("prize-form").addEventListener("submit", sendPrize);
    $("confirm-form").addEventListener("submit", confirmAction);
    $("add-attachment").addEventListener("click", () => addAttachment().focus());
    for (const [id, dismiss, busy] of [
        ["prize-dialog", closePrize, () => prize?.busy],
        ["confirm-dialog", closeConfirmation, () => confirmation?.busy],
    ]) {
        const dialog = $(id);
        dialog.querySelector("[data-close-dialog]").addEventListener("click", dismiss);
        dialog.addEventListener("cancel", event => {
            event.preventDefault();
            if (!busy()) dismiss();
        });
    }
}

session.start();
