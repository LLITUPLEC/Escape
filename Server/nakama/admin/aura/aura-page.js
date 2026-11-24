import {
    AuraConsole, AuraError, EFFECTS, MAX_SCHEDULE_SLOTS, SCHEDULE_EFFECTS, STORAGE_PATH,
    canonical, clockText, currentAndNext, defaultSchedule, displayMoscow, formOf,
    inputMoscow, minuteOf, payloadOf, scheduleOf, schedulePayload, slotWindows, stateOf,
} from "./aura-model.js";
import {AdminSession} from "../admin-client.js";

const $ = id => document.getElementById(id);
const labels = {inactive:"выключена", scheduled:"запланирована", running:"работает", finished:"закончилась"};
const errors = {
    invalid_origin:"Откройте страницу на домене Console или через локальный SSH-туннель.",
    invalid_date:"Проверьте дату и время начала по МСК.",
    invalid_duration:"Длительность ручной ауры — от 1 минуты до 365 дней. Минуты — от 0 до 59.",
    invalid_text:"Проверьте название и описание.",
    title_required:"Для включённой ауры укажите название.",
    invalid_effect:"Проверьте диапазоны бонусов ручной ауры.",
    invalid_schedule:"Проверьте цикл расписания и список аур.",
    invalid_slot_text:"Укажите название до 120 знаков и описание до 1500 знаков.",
    invalid_slot_time:"Проверьте время начала и длительность. Она задаётся целым числом минут и не может превышать длину цикла.",
    invalid_slot_effect:"Проверьте диапазоны свойств. В расписании числовые значения задаются целыми числами.",
    conflicting_slot_effects:"Выберите случайный аффикс для всех PvP или один аффикс для классической дуэли.",
    overlapping_slots:"Интервал пересекается с другой включённой аурой. Сдвиньте время, сократите длительность или выключите одну из аур.",
    invalid_row:"Ответ не является защищённой системной записью аур. Сохранение заблокировано.",
    invalid_response:"Console вернула неожиданный ответ. Загрузите данные заново.",
    unauthorized:"Сессия закончилась. Войдите на этой странице заново.",
    rate_limit:"Достигнут лимит запросов. Подождите немного перед повторным входом.",
    conflict:"Другой администратор изменил настройки. Загрузите актуальную версию.",
    connection:"Нет подтверждения от Console. Проверьте соединение и загрузите состояние с сервера.",
    uncertain:"Запись пока не подтверждена. Нажмите «Загрузить с сервера», чтобы сравнить состояние.",
    reload_required:"Сначала загрузите текущее состояние с сервера.",
    session_changed:"Сессия изменилась. Результат старого запроса не применён.",
    server_error:"Console не подтвердила действие. Загрузите текущее состояние перед повторным сохранением.",
};

let api;
let preview = null;
let busy = false;
let panel = "schedule";
let draft = scheduleOf(null);
let selectedId = null;

function message(text, kind = "", focus = false) {
    $("message").textContent = text;
    $("message").className = "notice " + kind;
    if (focus) $("message").focus();
}

function fail(error) {
    if (error?.slotId) selectSlot(error.slotId);
    const description = errors[error?.code] || "Загрузите состояние с сервера и повторите действие.";
    message(error?.slotTitle ? "«" + error.slotTitle + "». " + description : description, "error", true);
    preview = null;
    render();
}

function selectedSlot() {
    return draft.schedule.find(slot => slot.id === selectedId);
}

function manualForm() {
    const value = {
        active:$("active").checked, title:$("title").value, description:$("description").value,
        start:$("start").value, hours:$("hours").value, minutes:$("minutes").value,
    };
    for (const key of EFFECTS) value[key] = $(key).value;
    return value;
}

function fillManual(snapshot) {
    const values = formOf(snapshot);
    for (const [key,value] of Object.entries(values)) {
        if (key === "active") $(key).checked = value;
        else $(key).value = value;
    }
}

function fillSchedule(value) {
    draft = scheduleOf(value);
    if (!selectedSlot()) selectedId = draft.schedule[0]?.id || null;
    $("cycle-enabled").checked = draft.schedule_enabled;
    $("cycle-length").value = draft.schedule_cycle_minutes;
    renderSlots();
    renderSelectedSlot();
}

function fill(snapshot) {
    fillManual(snapshot);
    fillSchedule(snapshot?.value);
    preview = null;
}

function timeOrder(left,right) {
    return (left.start_minute ?? 1440) - (right.start_minute ?? 1440);
}

function effectText(key,value) {
    const effect = SCHEDULE_EFFECTS[key];
    if (effect.options) return effect.options[value] || "—";
    return (value>0 ? "+" : "") + (value ?? "—") + (effect.unit==="%" ? "%" : " " + effect.unit);
}

function effectGroups(slot) {
    return [...new Set(Object.entries(SCHEDULE_EFFECTS)
        .filter(([key]) => Object.hasOwn(slot,key)).map(([,effect]) => effect.group))].join(" · ");
}

function renderSlots() {
    const list = $("slot-list");
    const buttons = draft.schedule.slice().sort(timeOrder).map(slot => {
        const button = document.createElement("button");
        button.type = "button";
        button.className = "slot";
        button.dataset.slotId = slot.id;
        button.setAttribute("aria-pressed", String(slot.id === selectedId));
        const time = document.createElement("span");
        const windows = slotWindows(slot,draft.schedule_cycle_minutes);
        time.className = "slot-time";
        time.textContent = windows[0] || "—";
        const contents = document.createElement("span");
        contents.className = "slot-contents";
        const title = document.createElement("strong");
        title.textContent = typeof slot.title==="string" && slot.title.trim() ? slot.title.trim() : "Новая аура";
        const badges = document.createElement("span");
        badges.className = "slot-meta";
        const summary = effectGroups(slot) || "Без свойств";
        badges.textContent = slot.enabled ? summary : "Выключена · " + summary;
        contents.append(title,badges);
        const state = document.createElement("span");
        state.className = "slot-dot";
        state.classList.toggle("is-enabled",slot.enabled);
        state.setAttribute("aria-hidden","true");
        button.append(time,contents,state);
        return button;
    });
    list.replaceChildren(...buttons);
    if (!buttons.length) {
        const empty = document.createElement("p");
        empty.className = "muted small";
        empty.textContent = "В расписании пока нет аур.";
        list.append(empty);
    }
    $("add-slot").disabled = busy || draft.schedule.length>=MAX_SCHEDULE_SLOTS;
    $("cycle-note").textContent = draft.schedule_cycle_minutes===720
        ? "Время повторяется через 12 часов. Например, окно 18:00–20:00 действует и в 06:00–08:00."
        : "Каждое окно повторяется раз в сутки по московскому времени.";
}

function option(value,label) {
    const item = document.createElement("option");
    item.value = value;
    item.textContent = label;
    return item;
}

function renderEffects(slot) {
    const current = Object.entries(SCHEDULE_EFFECTS).filter(([key]) => Object.hasOwn(slot,key));
    const rows = current.map(([key,effect]) => {
        const row = document.createElement("div");
        row.className = "effect-row";
        const label = document.createElement("label");
        label.textContent = effect.label + (effect.unit ? ", " + effect.unit : "");
        const control = document.createElement(effect.options ? "select" : "input");
        control.dataset.effectKey = key;
        if (effect.options) {
            control.append(...Object.entries(effect.options).map(([value,title]) => option(value,title)));
        } else {
            control.type = "number";
            control.step = 1;
            control.min = effect.min;
            control.max = effect.max;
            control.placeholder = effect.min + "…" + effect.max;
        }
        control.value = slot[key] ?? "";
        label.append(control);
        const remove = document.createElement("button");
        remove.type = "button";
        remove.dataset.removeEffect = key;
        remove.className = "quiet";
        remove.textContent = "Убрать";
        remove.setAttribute("aria-label","Убрать свойство «" + effect.label + "»");
        row.append(label,remove);
        return row;
    });
    $("slot-effects").replaceChildren(...rows);
    const groups = new Map();
    for (const [key,effect] of Object.entries(SCHEDULE_EFFECTS)) {
        if (Object.hasOwn(slot,key) || (effect.exclusiveWith && Object.hasOwn(slot,effect.exclusiveWith))) continue;
        let group = groups.get(effect.group);
        if (!group) {
            group = document.createElement("optgroup");
            group.label = effect.group;
            groups.set(effect.group,group);
        }
        group.append(option(key,effect.label));
    }
    const select = $("effect-select");
    const prior = select.value;
    select.replaceChildren(...groups.values());
    if ([...select.options].some(item => item.value===prior)) select.value = prior;
    select.disabled = !groups.size;
    $("add-effect").disabled = !groups.size;
}

function setWindowPreview(slot) {
    const windows = slotWindows(slot,draft.schedule_cycle_minutes);
    const duration = slot.duration_minutes;
    let text = "Укажите начало и длительность.";
    if (Number.isInteger(duration) && duration>draft.schedule_cycle_minutes) text = "Длительность превышает длину цикла.";
    else if (windows.length) text = windows.join(" · ") + " МСК";
    $("slot-window").textContent = text;
}

function renderSelectedSlot() {
    const slot = selectedSlot();
    $("no-slot").hidden = !!slot;
    $("slot-fields").hidden = !slot;
    if (!slot) return;
    $("slot-enabled").checked = slot.enabled;
    $("slot-title").value = slot.title ?? "";
    $("slot-description").value = slot.description ?? "";
    $("slot-start").value = clockText(slot.start_minute);
    $("slot-duration").value = slot.duration_minutes ?? "";
    $("slot-duration").max = draft.schedule_cycle_minutes;
    setWindowPreview(slot);
    renderEffects(slot);
}

function selectSlot(id) {
    selectedId = id;
    renderSlots();
    renderSelectedSlot();
}

function invalidatePreview() {
    if (!preview) return;
    preview = null;
    $("preview-card").hidden = true;
    $("save").disabled = true;
}

function renderStatus() {
    const value = api.snapshot?.value;
    const {current,next} = currentAndNext(value,api.snapshot);
    const loaded = api.snapshot!==undefined;
    $("status-label").textContent = current?.manual ? "СЕЙЧАС · РУЧНАЯ АУРА" : "СЕЙЧАС";
    $("status").textContent = !loaded ? "Нужна загрузка" : current ? current.slot.title || "Аура работает" : "Ауры нет";
    $("current-window").textContent = loaded && current?.end ? "До " + displayMoscow(current.end) : "";
    $("next-title").textContent = loaded && next ? next.slot.title || "Без названия" : "—";
    $("next-window").textContent = loaded && next ? displayMoscow(next.start) : "";
    if (loaded && !next) {
        $("next-window").textContent = value?.schedule_enabled ? "Нет включённых аур" : "Расписание выключено";
    }
}

function render() {
    const authenticated = !!api?.token;
    $("editor").hidden = !authenticated;
    $("reload").disabled = busy;
    $("backup").disabled = busy || !api?.snapshot;
    $("save").disabled = busy || !preview || !authenticated || api.snapshot===undefined || !!api.pending;
    $("preview-card").hidden = !preview || !authenticated;
    $("schedule-panel").inert = busy;
    $("manual-panel").inert = busy;
    $("show-schedule").disabled = busy;
    $("show-manual").disabled = busy;
    $("schedule-preview").disabled = api?.snapshot===undefined || !!api.pending;
    $("preview").disabled = api?.snapshot===undefined || !!api.pending;
    $("disable").disabled = api?.snapshot===undefined || !!api.pending;
    $("add-slot").disabled = draft.schedule.length>=MAX_SCHEDULE_SLOTS;
    if (!authenticated) return;
    renderStatus();
    try {
        const check = payloadOf(manualForm(),api.snapshot);
        $("end-preview").textContent = "Окончание · " + displayMoscow(check.ends_at_unix);
    } catch {
        $("end-preview").textContent = "Укажите корректное время начала и длительность.";
    }
}

function showPanel(name) {
    if (panel!==name) invalidatePreview();
    panel = name;
    for (const key of ["schedule","manual"]) {
        $(key+"-panel").hidden = panel!==key;
        $("show-"+key).setAttribute("aria-pressed",String(panel===key));
    }
}

function nextFreeSlot() {
    const cycle = draft.schedule_cycle_minutes;
    const used = Array(cycle).fill(false);
    for (const slot of draft.schedule) {
        if (!slot.enabled || !Number.isInteger(slot.start_minute) || !Number.isInteger(slot.duration_minutes)) continue;
        for (let offset=0;offset<Math.min(slot.duration_minutes,cycle);offset++) used[(slot.start_minute+offset)%cycle] = true;
    }
    const preferred = 720%cycle;
    let bestStart = preferred;
    let bestDuration = 0;
    for (let index=0;index<cycle && bestDuration<120;index++) {
        const start = (preferred+index)%cycle;
        if (used[start]) continue;
        let duration = 1;
        while (duration<120 && !used[(start+duration)%cycle]) duration++;
        if (duration>bestDuration) {
            bestStart = start;
            bestDuration = duration;
        }
    }
    return {
        id:"aura-"+crypto.randomUUID(), title:"", description:"",
        enabled:bestDuration>0, start_minute:cycle===720 ? bestStart+720 : bestStart,
        duration_minutes:bestDuration || 120,
    };
}

async function action(fn) {
    if (busy) return;
    busy = true;
    render();
    try { await fn(); }
    catch(error) { fail(error); }
    finally {
        busy = false;
        render();
    }
}

function prepare(value,kind) {
    const recurring = kind==="schedule";
    preview = {value,kind,version:api.snapshot?.version || "*",
        fingerprint:canonical(recurring ? draft : manualForm())};
    $("preview-title").textContent = recurring ? "Проверка расписания" : value.active ? value.title : "Отключение ручной ауры";
    $("preview-window").textContent = !recurring && value.active && value.started_at_unix && value.ends_at_unix
        ? displayMoscow(value.started_at_unix) + " → " + displayMoscow(value.ends_at_unix) : "";
    const list = $("preview-list");
    list.replaceChildren();
    function addLine(title,detail) {
        const item = document.createElement("li");
        const heading = document.createElement("strong");
        heading.textContent = title;
        item.append(heading,document.createTextNode(detail ? " · " + detail : ""));
        list.append(item);
    }
    if (recurring) {
        const enabled = value.schedule.filter(slot => slot.enabled).length;
        const cycle = value.schedule_cycle_minutes===720 ? "дважды в сутки" : "ежедневно";
        const status = value.schedule_enabled ? "Расписание включено, повтор " + cycle + "." : "Расписание выключено.";
        $("preview-summary").textContent = status + " Включено аур: " + enabled + " из " + value.schedule.length + ".";
        for (const slot of value.schedule.slice().sort(timeOrder)) {
            const effectSummary = Object.entries(SCHEDULE_EFFECTS)
                .filter(([key]) => Object.hasOwn(slot,key))
                .map(([key,effect]) => effect.label + ": " + effectText(key,slot[key]));
            const details = [...slotWindows(slot,value.schedule_cycle_minutes),slot.enabled ? "" : "выключена",...effectSummary].filter(Boolean);
            addLine(slot.title,details.join(" · "));
        }
    } else {
        $("preview-summary").textContent = value.active
            ? "После публикации настроек ручная аура " + labels[stateOf(value,null)] + "."
            : "После обновления настроек снова будут действовать окна расписания.";
    }
    $("payload").textContent = JSON.stringify(value,null,2);
    $("version").textContent = api.snapshot ? "Версия записи · " + api.snapshot.version : "Будет создана новая запись";
    $("save").textContent = recurring ? "Сохранить расписание" : value.active ? "Сохранить ручную ауру" : "Отключить ручную ауру";
    render();
    $("preview-title").focus();
}

const session = new AdminSession("aura", {
    open: () => {
        if (!api) return;
        api.token = "admin-session";
        message("Загружаем настройки…");
        action(async () => {
            fill(await api.load());
            showPanel("schedule");
            message("Настройки загружены.", "success");
        });
    },
    close: () => {
        if (!api) return;
        api.token = "";
        api.snapshot = undefined;
        api.pending = null;
        api.epoch++;
        preview = null;
        fill(null);
        render();
    },
});
try {
    api = new AuraConsole(location.origin, (url, options) => {
        if (url !== location.origin + STORAGE_PATH) throw new AuraError("invalid_path");
        const body = options.body === undefined ? undefined : JSON.parse(options.body);
        return session.aura(options.method, body, options.signal);
    });
} catch (error) { fail(error); }

$("reload").addEventListener("click",()=>action(async()=>{
    const pending = !!api.pending;
    const result = await api.reconcile();
    fill(result.row);
    message(pending
        ? result.matched ? "Предыдущая запись найдена и подтверждена." : "Настройки сервера отличаются от предыдущего предпросмотра."
        : "Актуальные настройки загружены.","success");
}));
$("show-schedule").addEventListener("click",()=>showPanel("schedule"));
$("show-manual").addEventListener("click",()=>showPanel("manual"));

$("slot-list").addEventListener("click",event=>{
    const button = event.target.closest("button[data-slot-id]");
    if (!button) return;
    selectSlot(button.dataset.slotId);
    $("slot-list").querySelector('[aria-pressed="true"]')?.focus({preventScroll:true});
});
$("cycle-enabled").addEventListener("change",()=>{
    draft.schedule_enabled = $("cycle-enabled").checked;
    invalidatePreview();
});
$("cycle-length").addEventListener("change",()=>{
    draft.schedule_cycle_minutes = Number($("cycle-length").value);
    renderSlots();
    renderSelectedSlot();
    invalidatePreview();
});
$("load-preset").addEventListener("click",()=>{
    fillSchedule(defaultSchedule());
    invalidatePreview();
    message("Шаблон загружен в форму. Проверьте расписание и сохраните его, чтобы запустить цикл.");
});
$("add-slot").addEventListener("click",()=>{
    if (draft.schedule.length>=MAX_SCHEDULE_SLOTS) return;
    const slot = nextFreeSlot();
    draft.schedule.push(slot);
    selectSlot(slot.id);
    invalidatePreview();
    if (!slot.enabled) message("Все окна заняты. Новая аура добавлена выключенной. Освободите место в цикле, чтобы включить её.");
    $("slot-title").focus();
});
$("remove-slot").addEventListener("click",()=>{
    draft.schedule = draft.schedule.filter(slot => slot.id!==selectedId);
    selectSlot(draft.schedule[0]?.id || null);
    invalidatePreview();
    (selectedSlot() ? $("slot-list").querySelector('[aria-pressed="true"]') : $("add-slot"))?.focus();
});
const slotControls = {
    "slot-enabled":["enabled",control=>control.checked],
    "slot-title":["title",control=>control.value],
    "slot-description":["description",control=>control.value],
    "slot-start":["start_minute",control=>minuteOf(control.value)],
    "slot-duration":["duration_minutes",control=>control.valueAsNumber || null],
};
$("slot-fields").addEventListener("input",event=>{
    const slot = selectedSlot(), control = event.target;
    const binding = slotControls[control.id];
    if (!slot) return;
    if (binding) {
        const [key,read] = binding;
        slot[key] = read(control);
        renderSlots();
        setWindowPreview(slot);
    } else if (control.dataset.effectKey) {
        const key = control.dataset.effectKey;
        const effect = SCHEDULE_EFFECTS[key];
        if (effect.options) {
            slot[key] = effect.numericOptions ? Number(control.value) : control.value;
        } else {
            slot[key] = Number.isNaN(control.valueAsNumber) ? null : control.valueAsNumber;
        }
    }
    invalidatePreview();
});
$("add-effect").addEventListener("click",()=>{
    const slot = selectedSlot(), key = $("effect-select").value, effect = SCHEDULE_EFFECTS[key];
    if (!slot || !effect || Object.hasOwn(slot,key) || (effect.exclusiveWith && Object.hasOwn(slot,effect.exclusiveWith))) return;
    slot[key] = effect.defaultValue ?? (effect.options ? Object.keys(effect.options)[0] : 0);
    renderEffects(slot);
    renderSlots();
    invalidatePreview();
    $("slot-effects").querySelector('[data-effect-key="'+key+'"]')?.focus();
});
$("slot-effects").addEventListener("click",event=>{
    const key = event.target.closest("button[data-remove-effect]")?.dataset.removeEffect;
    const slot = selectedSlot();
    if (!key || !slot) return;
    delete slot[key];
    renderEffects(slot);
    renderSlots();
    invalidatePreview();
    $("effect-select").focus();
});
$("schedule-panel").addEventListener("submit",event=>{
    event.preventDefault();
    try {
        if (api.snapshot===undefined || api.pending) throw new AuraError("reload_required");
        prepare(schedulePayload(draft,api.snapshot),"schedule");
    } catch(error) { fail(error); }
});
$("aura-form").addEventListener("submit",event=>{
    event.preventDefault();
    try {
        if (api.snapshot===undefined || api.pending) throw new AuraError("reload_required");
        prepare(payloadOf(manualForm(),api.snapshot),"manual");
    } catch(error) { fail(error); }
});
$("aura-form").addEventListener("input",()=>{
    invalidatePreview();
    render();
});
$("now").addEventListener("click",()=>{
    $("start").value = inputMoscow(Math.floor(Date.now()/1000));
    invalidatePreview();
    render();
});
$("disable").addEventListener("click",()=>{
    try {
        if (api.snapshot===undefined || api.pending) throw new AuraError("reload_required");
        prepare({...api.snapshot?.value, active:false},"manual");
    } catch(error) { fail(error); }
});
$("save").addEventListener("click",()=>action(async()=>{
    const intent = preview;
    const recurring = intent?.kind==="schedule";
    if (!intent || intent.fingerprint!==canonical(recurring ? draft : manualForm()) || intent.version!==(api.snapshot?.version || "*")) {
        throw new AuraError("reload_required");
    }
    await api.save(intent.value);
    if (recurring) fillSchedule(api.snapshot.value);
    else fillManual(api.snapshot);
    preview = null;
    message(recurring ? "Расписание сохранено и подтверждено." : "Настройки ручной ауры сохранены и подтверждены.","success",true);
}));
$("backup").addEventListener("click",()=>{
    if (!api.snapshot) return;
    const blob = new Blob([JSON.stringify({collection:"duel_match3_server_aura",key:"active",snapshot:api.snapshot},null,2)],{type:"application/json"});
    const url = URL.createObjectURL(blob), anchor = document.createElement("a");
    anchor.href = url;
    anchor.download = "escape-aura-"+new Date().toISOString().replaceAll(":","-")+".json";
    anchor.click();
    setTimeout(()=>URL.revokeObjectURL(url),1000);
});

setInterval(()=>{
    if (api?.token) renderStatus();
},1000);
render();
session.start();
