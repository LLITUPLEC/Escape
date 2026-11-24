import {AdminError, AdminSession, describeError, el, setNotice} from "./admin-client.js";

const form = document.getElementById("settings-form");
const groups = document.getElementById("settings-sections");
const notice = document.getElementById("settings-notice");
const save = document.getElementById("settings-save");
const reload = document.getElementById("settings-reload");
const search = document.getElementById("settings-search");
const empty = document.getElementById("settings-empty");
const maintenanceForm = document.getElementById("maintenance-form");
const maintenanceDelay = document.getElementById("maintenance-delay");
const maintenanceDuration = document.getElementById("maintenance-duration");
const maintenanceStatus = document.getElementById("maintenance-state");
const maintenanceCountdown = document.getElementById("maintenance-countdown");
const maintenanceWindow = document.getElementById("maintenance-window");
const maintenanceStart = document.getElementById("maintenance-start");
const maintenanceEnd = document.getElementById("maintenance-end");
const maintenanceSchedule = document.getElementById("maintenance-schedule");
const maintenanceCancel = document.getElementById("maintenance-cancel");
const maintenanceRefresh = document.getElementById("maintenance-refresh");
const maintenanceNotice = document.getElementById("maintenance-notice");
const maintenanceLabels = {off: "Игровой сервер открыт", scheduled: "Отключение запланировано", active: "Идут технические работы"};
const moscowDateTime = new Intl.DateTimeFormat("ru-RU", {timeZone: "Europe/Moscow", dateStyle: "medium", timeStyle: "short"});
const session = new AdminSession("settings", {open, close: clear});
const inputs = new Map();
let sections = [];
let version = "";
let pending = null;
let maintenance = null;
let maintenanceRequest;
let maintenancePoll;
let maintenanceClock;
let maintenanceReadFailed = false;

function open() {
    load();
    loadMaintenance();
    maintenancePoll = window.setInterval(() => loadMaintenance(undefined, true), 5000);
    maintenanceClock = window.setInterval(renderMaintenanceCountdown, 1000);
    if (location.hash === "#maintenance") document.getElementById("maintenance").scrollIntoView();
}

function clear() {
    pending?.abort();
    pending = null;
    maintenanceRequest?.abort();
    maintenanceRequest = undefined;
    window.clearInterval(maintenancePoll);
    window.clearInterval(maintenanceClock);
    maintenance = null;
    maintenanceReadFailed = false;
    maintenanceForm.reset();
    setNotice(maintenanceNotice);
    renderMaintenance();
    version = "";
    inputs.clear();
    sections = [];
    groups.replaceChildren();
    empty.hidden = true;
    refresh();
}

function valueOf({input, options}) {
    if (input.type === "checkbox") return input.checked;
    if (input.type === "number") return input.valueAsNumber;
    if (options) return options[Number(input.value)]?.value;
    return input.value;
}

function changes() {
    const result = {};
    for (const [key, entry] of inputs) {
        if (entry.readonly) continue;
        const next = valueOf(entry);
        const {value} = entry;
        if (next !== value) result[key] = next;
    }
    return result;
}

function refresh() {
    const busy = pending !== null;
    save.disabled = busy || !version || Object.keys(changes()).length === 0;
    reload.disabled = busy;
    for (const entry of inputs.values()) {
        entry.input.disabled = busy || entry.readonly;
        if (entry.reset) {
            entry.reset.disabled = busy;
            entry.reset.hidden = Object.is(valueOf(entry), entry.default);
        }
    }
}

function filter() {
    const query = search.value.trim().toLocaleLowerCase("ru");
    let visible = 0;
    for (const section of sections) {
        let matches = 0;
        for (const field of section.fields) {
            field.row.hidden = query !== "" && !field.search.includes(query);
            if (!field.row.hidden) matches++;
        }
        section.element.hidden = matches === 0;
        visible += matches;
    }
    empty.hidden = !version || visible > 0;
}

function optionsFor(field) {
    if (field.kind === "rows") {
        return ["По правилам режима", "0 рядов", "1 ряд", "2 ряда"].map((label, index) => ({label, value: index - 1}));
    }
    return field.kind === "enum" ? field.options : null;
}

function setValue(entry, value) {
    if (entry.input.type === "checkbox") entry.input.checked = value;
    else if (entry.options) entry.input.value = entry.options.findIndex(option => Object.is(option.value, value));
    else entry.input.value = value;
}

function render(response) {
    if (typeof response.version !== "string" || !Array.isArray(response.sections)) throw new Error("settings_shape");
    const fragment = document.createDocumentFragment();
    const nextInputs = new Map();
    const nextSections = [];
    for (const section of response.sections) {
        const group = el("fieldset", "settings-card");
        group.append(el("legend", "", section.title));
        if (section.hint) group.append(el("p", "muted small", section.hint));
        const fields = el("div", "settings-fields");
        const searchable = {element: group, fields: []};
        for (const field of section.fields) {
            if (typeof field.key !== "string" || nextInputs.has(field.key)) throw new Error("settings_shape");
            const row = el("div", "setting-row");
            const label = el("label", "setting-label");
            const caption = el("span", "", field.label);
            caption.id = "setting-label-" + field.key;
            const options = optionsFor(field);
            if (field.kind === "enum" && (!Array.isArray(options) || options.length === 0)) throw new Error("settings_shape");
            const input = el(options ? "select" : field.multiline ? "textarea" : "input");
            input.id = "setting-input-" + field.key;
            input.setAttribute("aria-labelledby", caption.id);
            const readonly = field.readonly === true;
            const entry = {input, value: field.value, readonly, options, default: field.default};
            if (options) {
                for (const [index, source] of options.entries()) {
                    const option = el("option", "", source.label);
                    option.value = index;
                    input.append(option);
                }
                if (!options.some(option => Object.is(option.value, field.value))) throw new Error("settings_shape");
            } else if (field.kind === "boolean" || field.kind === "bool") {
                if (typeof field.value !== "boolean") throw new Error("settings_shape");
                input.type = "checkbox";
                input.className = "setting-toggle";
            } else {
                input.required = field.min === undefined || field.min > 0 || field.kind === "number";
                if (!field.multiline) input.type = field.kind === "number" ? "number" : "text";
                if (field.kind === "number") {
                    input.min = field.min;
                    input.max = field.max;
                    input.step = field.step;
                } else {
                    if (Number.isInteger(field.min)) input.minLength = field.min;
                    if (Number.isInteger(field.max)) input.maxLength = field.max;
                }
            }
            setValue(entry, field.value);
            label.append(caption, input);
            row.append(label);
            if (field.hint) {
                const hint = el("p", "setting-hint muted small", field.hint);
                hint.id = "setting-hint-" + field.key;
                input.setAttribute("aria-describedby", hint.id);
                row.append(hint);
            }
            if (!readonly && Object.hasOwn(field, "default")) {
                entry.reset = el("button", "setting-reset quiet", "По умолчанию");
                entry.reset.type = "button";
                entry.reset.addEventListener("click", () => {
                    setValue(entry, field.default);
                    refresh();
                });
                row.append(entry.reset);
            }
            row.classList.toggle("setting-readonly", readonly);
            fields.append(row);
            nextInputs.set(field.key, entry);
            searchable.fields.push({
                row, search: [section.title, section.hint, field.key, field.label, field.hint].filter(Boolean).join(" ").toLocaleLowerCase("ru"),
            });
        }
        group.append(fields);
        fragment.append(group);
        nextSections.push(searchable);
    }
    inputs.clear();
    for (const [key, entry] of nextInputs) inputs.set(key, entry);
    sections = nextSections;
    version = response.version;
    groups.replaceChildren(fragment);
    filter();
}

async function request(body, success) {
    if (pending) return;
    const controller = new AbortController();
    pending = controller;
    refresh();
    setNotice(notice, body.action === "settings_save" ? "Сохраняем…" : "Загружаем…");
    try {
        const response = await session.data(body, controller.signal);
        if (pending !== controller) return;
        render(response);
        setNotice(notice, success, "success");
    } catch (error) {
        if (pending === controller && error.code !== "session_changed") setNotice(notice, describeError(error), "error");
    } finally {
        if (pending === controller) {
            pending = null;
            refresh();
        }
    }
}

function load() {
    return request({action: "settings_get"}, "");
}

function formatMaintenanceTime(ms) {
    const seconds = Math.ceil(ms / 1000);
    if (seconds < 60) return `${seconds} с`;
    const minutes = Math.ceil(seconds / 60);
    if (minutes < 60) return `${minutes} мин`;
    const remainder = minutes % 60;
    return `${Math.floor(minutes / 60)} ч` + (remainder === 0 ? "" : ` ${remainder} мин`);
}

function readMaintenance(response) {
    const {schema, state, starts_at_unix_ms: start, ends_at_unix_ms: end, server_time_unix_ms: serverTime} = response;
    const validTime = value => Number.isSafeInteger(value) && value >= 0 && value <= 8_640_000_000_000_000;
    const timed = start > 0 && end > start;
    const untimed = start === 0 && end === 0;
    if (schema !== 1 || !Object.hasOwn(maintenanceLabels, state) || response.maintenance !== (state === "active") ||
        ![start, end, serverTime].every(validTime) || serverTime === 0 ||
        !(state === "off" ? untimed : state === "scheduled" ? timed : timed || untimed)) throw new AdminError("invalid_response");
    return {state, start, end, serverTime, observedAt: performance.now()};
}

function renderMaintenanceCountdown() {
    const scheduled = maintenance?.state === "scheduled";
    const deadline = scheduled ? maintenance.start : maintenance?.end;
    maintenanceCountdown.hidden = !deadline;
    if (!deadline) return;
    const remaining = deadline - maintenance.serverTime - (performance.now() - maintenance.observedAt);
    maintenanceCountdown.textContent = remaining > 0
        ? (scheduled ? "До отключения " : "До открытия по плану ") + formatMaintenanceTime(remaining)
        : scheduled ? "Ожидаем отключения сервера…" : "Ожидаем подтверждения, что сервер открыт…";
}

function renderMaintenance() {
    const state = maintenance?.state;
    const editable = state === "off";
    const busy = maintenanceRequest !== undefined;
    const label = state ? maintenanceLabels[state] : maintenanceReadFailed ? "Статус недоступен" : "Проверяем состояние сервера…";
    if (maintenanceStatus.textContent !== label) maintenanceStatus.textContent = label;
    maintenanceStatus.dataset.state = state || "";
    maintenanceForm.hidden = !!state && !editable;
    maintenanceDelay.disabled = maintenanceDuration.disabled = maintenanceSchedule.disabled = !editable || busy;
    maintenanceSchedule.hidden = maintenanceForm.hidden;
    maintenanceCancel.hidden = !state || editable;
    maintenanceCancel.disabled = busy;
    maintenanceCancel.textContent = state === "active" ? "Открыть сервер сейчас" : "Отменить отключение";
    maintenanceRefresh.disabled = busy || !session.username;
    maintenanceWindow.hidden = !maintenance?.start;
    if (!maintenanceWindow.hidden) {
        for (const [element, value] of [[maintenanceStart, maintenance.start], [maintenanceEnd, maintenance.end]]) {
            const date = new Date(value);
            element.dateTime = date.toISOString();
            element.textContent = moscowDateTime.format(date);
        }
    }
    renderMaintenanceCountdown();
}

async function loadMaintenance(body, quiet = false) {
    if (!session.username || maintenanceRequest) return;
    const controller = new AbortController();
    maintenanceRequest = controller;
    renderMaintenance();
    if (!quiet) setNotice(maintenanceNotice, body ? "Сохраняем…" : "Проверяем статус…");
    let refreshAfterFailure = false;
    try {
        const response = await session.maintenance(body, controller.signal);
        if (maintenanceRequest !== controller) return;
        const next = readMaintenance(response);
        if (body && (body.action === "cancel") !== (next.state === "off")) throw new AdminError("invalid_response");
        maintenance = next;
        if (body) {
            const message = body.action === "schedule" ? "Расписание сохранено."
                : "Игровой сервер открыт.";
            setNotice(maintenanceNotice, message, "success");
        } else if (!quiet || maintenanceReadFailed) setNotice(maintenanceNotice);
        maintenanceReadFailed = false;
    } catch (error) {
        if (maintenanceRequest === controller && error.code !== "session_changed") {
            if (!body) {
                maintenance = null;
                maintenanceReadFailed = true;
            } else refreshAfterFailure = true;
            setNotice(maintenanceNotice, describeError(error), "error");
        }
    } finally {
        if (maintenanceRequest === controller) {
            maintenanceRequest = undefined;
            renderMaintenance();
            if (refreshAfterFailure) loadMaintenance(undefined, true);
        }
    }
}

maintenanceForm.addEventListener("submit", event => {
    event.preventDefault();
    if (maintenanceSchedule.disabled || !maintenanceForm.reportValidity()) return;
    const delay = maintenanceDelay.valueAsNumber;
    const duration = maintenanceDuration.valueAsNumber;
    const shutdown = delay === 0 ? "Игровой сервер закроется сразу." : `Игровой сервер закроется через ${formatMaintenanceTime(delay * 60_000)}.`;
    if (window.confirm(`${shutdown} Плановая продолжительность ${formatMaintenanceTime(duration * 60_000)}. Подтвердить?`)) {
        loadMaintenance({action: "schedule", delay_minutes: delay, duration_minutes: duration});
    }
});
maintenanceCancel.addEventListener("click", () => {
    if (maintenanceCancel.disabled || maintenanceCancel.hidden) return;
    if (window.confirm(maintenance.state === "active" ? "Открыть игровой сервер сейчас?" : "Отменить запланированное отключение?")) {
        loadMaintenance({action: "cancel", starts_at_unix_ms: maintenance.start});
    }
});
maintenanceRefresh.addEventListener("click", () => loadMaintenance());

reload.addEventListener("click", () => {
    if (Object.keys(changes()).length && !window.confirm("Загрузить серверные значения и сбросить несохранённые правки?")) return;
    load();
});
form.addEventListener("input", refresh);
search.addEventListener("input", filter);
search.addEventListener("keydown", event => {
    if (event.key === "Enter") event.preventDefault();
});
form.addEventListener("submit", event => {
    event.preventDefault();
    if (pending || save.disabled) return;
    if (!form.checkValidity()) {
        search.value = "";
        filter();
        form.reportValidity();
        return;
    }
    request({action: "settings_save", version, changes: changes()}, "Настройки сохранены.");
});
session.start();
