// Run with Playwright installed, or set ESCAPE_ADMIN_PLAYWRIGHT to its module path.
// ESCAPE_ADMIN_CHROME optionally selects an installed Chromium/Chrome executable.
import assert from "node:assert/strict";
import {mkdir, readFile} from "node:fs/promises";
import {createRequire} from "node:module";
import {fileURLToPath} from "node:url";

const require = createRequire(import.meta.url);
const {chromium} = require(process.env.ESCAPE_ADMIN_PLAYWRIGHT || "playwright");
const browser = await chromium.launch({executablePath: process.env.ESCAPE_ADMIN_CHROME, headless: true});
const origin = "http://localhost:54321";
const prefix = "/escape-admin/";
const staticRoot = new URL("../admin/", import.meta.url);
const screenshots = new URL("../../../.cache/qa/escape-admin/", import.meta.url);
const securityHeaders = await readFile(new URL("../deploy/escape-admin-headers.conf", import.meta.url), "utf8");
const csp = securityHeaders.match(/Content-Security-Policy "([^"]+)"/)?.[1];
assert.ok(csp);
const asset = /^(?:(?:aura|log|players|settings)\/)?[a-z][a-z-]*\.(?:html|js|css)$/;
const mime = {html: "text/html", js: "text/javascript", css: "text/css"};
const name = "Шахтёр <номер 2>";
const player = {id: "00000000-0000-0000-0000-000000000002", nickname: name, email: "miner@example.test", login: "miner", online: true, banned: false, created_at: "2026-11-11T08:01:00Z"};
const other = {...player, id: "00000000-0000-0000-0000-000000000003", nickname: "Проводник", email: "guide@example.test", login: "guide", online: false};
const fixture = {players: [player, other], visits: [], mutations: [], logins: 0, aura: null};
const maintenanceOff = {state: "off", maintenance: false, starts_at_unix_ms: 0, ends_at_unix_ms: 0};
fixture.maintenance = maintenanceOff;
fixture.maintenanceActions = [];
const settings = {ok: true, version: "*", sections: [{
    title: "Турнир руды", fields: [
        {key: "arena.ore.500.entry", label: "Входной взнос", kind: "number", min: 1, max: 1000000, step: 1, value: 500, default: 500},
        {key: "bots.ore.sf", label: "Полуфинал", kind: "rows", value: -1},
        {key: "bots.ore.final", label: "Финал", kind: "rows", value: -1},
    ],
}, {
    title: "Автоматические соперники", hint: "Правила подбора", fields: [
        {key: "bots.fill_enabled", label: "Добавлять ботов", kind: "boolean", value: true, default: true,
            hint: "Подбор участников при ожидании в очереди."},
        {key: "bots.name_source", label: "Имена ботов", kind: "enum", value: "pool", default: "pool",
            options: [{value: "pool", label: "Пул игроков"}, {value: "catalog", label: "Каталог"}]},
        {key: "bots.policy", label: "Политика подбора", kind: "enum", value: 1, default: 1,
            options: [{value: 1, label: "Случайный"}, {value: 0, label: "Последовательный"}]},
        {key: "bots.fixed_board", label: "Ширина поля", kind: "number", value: 6, min: 4, max: 8, step: 1,
            readonly: true, hint: "Изменение требует обновления клиента."},
        {key: "bots.compatibility", label: "Совместимость клиента", kind: "boolean", value: true, readonly: true},
    ],
}, {
    title: "Объявления", fields: [
        {key: "server.message", label: "Сообщение сервера", kind: "text", multiline: true, min: 0, max: 30000, value: "", default: ""},
    ],
}]};
const largeMessage = "  Информация для игроков\n" + "новое значение ".repeat(1500) + "  ";
const settingsChanges = {
    "arena.ore.500.entry": 650, "bots.ore.sf": 1, "bots.ore.final": 2,
    "bots.fill_enabled": false, "bots.name_source": "catalog", "bots.policy": 0, "server.message": largeMessage,
};
let settingsWrites = 0;
const context = await browser.newContext({viewport: {width: 1366, height: 850}});
const page = await context.newPage();
page.setDefaultTimeout(8000);
const errors = [];
page.on("pageerror", error => errors.push(String(error)));

async function json(route, data, status = 200, headers) {
    await route.fulfill({status, json: data, headers});
}

await context.route("**/*", async route => {
    const request = route.request();
    const url = new URL(request.url());
    if (url.origin !== origin || !url.pathname.startsWith(prefix)) return route.abort();
    const path = url.pathname.slice(prefix.length);
    const headers = await request.allHeaders();
    assert.equal(headers.authorization, undefined);
    if (!path.startsWith("api/")) {
        if (request.isNavigationRequest()) fixture.visits.push(path);
        const file = path.endsWith("/") || !path ? path + "index.html" : path;
        assert.match(file, asset);
        return route.fulfill({body: await readFile(new URL(file, staticRoot)), contentType: mime[file.split(".").at(-1)] + "; charset=utf-8",
            headers: {"content-security-policy": csp}});
    }
    assert.equal(request.method() === "GET" || headers["content-type"] === "application/json", true);
    const body = request.postDataJSON();
    if (path === "api/login") {
        fixture.logins++;
        if (body.password !== "fixture-password") return json(route, {ok: false, message: "login_denied"}, 401);
        assert.equal(body.username, "escape-admin");
        assert.equal(body.mfa, "123456");
        return json(route, {ok: true}, 200, {"set-cookie": "escape_fixture=yes; HttpOnly; Path=/escape-admin/; SameSite=Strict"});
    }
    if (!headers.cookie?.includes("escape_fixture=yes")) return json(route, {ok: false}, 401);
    if (path === "api/session") return json(route, {ok: true, username: "escape-admin"});
    if (path === "api/logout") return json(route, {ok: true}, 200, {"set-cookie": "escape_fixture=; HttpOnly; Path=/escape-admin/; Max-Age=0"});
    if (path === "api/maintenance") {
        const now = Date.now();
        if (request.method() === "POST") {
            fixture.maintenanceActions.push(body);
            if (body.action === "schedule") {
                assert.equal(fixture.maintenance.state, "off");
                assert.ok(Number.isInteger(body.delay_minutes) && Number.isInteger(body.duration_minutes));
                const start = now + body.delay_minutes * 60_000;
                fixture.maintenance = {state: body.delay_minutes ? "scheduled" : "active", maintenance: body.delay_minutes === 0,
                    starts_at_unix_ms: start, ends_at_unix_ms: start + body.duration_minutes * 60_000};
            } else {
                assert.equal(body.action, "cancel");
                if (fixture.supersedeMaintenance) {
                    fixture.supersedeMaintenance = false;
                    fixture.maintenance.starts_at_unix_ms += 60_000;
                    fixture.maintenance.ends_at_unix_ms += 60_000;
                }
                if (body.starts_at_unix_ms !== fixture.maintenance.starts_at_unix_ms) {
                    return json(route, {ok: false, message: "maintenance_conflict"}, 409);
                }
                if (fixture.maintenanceUnhealthy) return json(route, {ok: false, message: "maintenance_unavailable"}, 503);
                fixture.maintenance = maintenanceOff;
            }
        } else assert.equal(request.method(), "GET");
        return json(route, {ok: true, schema: 1, server_time_unix_ms: now, ...fixture.maintenance});
    }
    if (path === "api/aura") {
        if (request.method() === "PUT") {
            assert.equal(body.collection, "duel_match3_server_aura");
            assert.equal(body.permission_read, 0);
            assert.equal(body.permission_write, 0);
            assert.equal(body.version, "*");
            fixture.aura = {...body, version: "fixture-v1"};
        }
        return fixture.aura ? json(route, fixture.aura) : json(route, {}, 404);
    }
    assert.equal(path, "api/data");
    if (body.action === "settings_get") return json(route, settings);
    if (body.action === "settings_save") {
        assert.equal(body.version, settings.version);
        assert.deepEqual(body.changes, settingsChanges);
        assert.ok(Buffer.byteLength(JSON.stringify(body)) > 16384);
        if (++settingsWrites === 1) {
            settings.version = "fixture-concurrent";
            return json(route, {ok: false, err: "settings_conflict"});
        }
        for (const section of settings.sections)
            for (const field of section.fields)
                if (Object.hasOwn(body.changes, field.key)) field.value = body.changes[field.key];
        settings.version = "fixture-saved";
        return json(route, settings);
    }
    if (body.action === "logs") {
        assert.match(body.date, /^\d{4}-\d{2}-\d{2}$/);
        return json(route, {ok: true, date: body.date, new_accounts_total: 7, new_accounts_day: 0, game_entries_day: 8,
            page: body.page, page_size: 1, total_entries: 2, entries: [{email: player.email, nickname: name, entered_at: "2026-11-17T08:01:00Z"}]});
    }
    if (body.action === "players") {
        const filtered = fixture.players.filter(account => (body.status === "all" || account.online === (body.status === "online"))
            && [account.login, account.email, account.nickname].some(value => value.toLowerCase().includes(body.query.toLowerCase())));
        return json(route, {ok: true, page: body.page, page_size: 50, total: filtered.length, players: filtered});
    }
    if (body.action === "catalog") return json(route, {ok: true, resources: [{id: "gold", name: "Золото"}],
        items: [{id: "eq_t2_normal_helmet", name: "Каска шахтёра · ТИР-2"}]});
    fixture.mutations.push(body);
    assert.equal(body.user_id, player.id);
    if (body.action === "grant") {
        assert.match(body.request_id, /^[0-9a-f-]{36}$/);
        assert.deepEqual(body.attachments, [
            {type: "item", id: "eq_t2_normal_helmet", amount: 1}, {type: "resource", id: "gold", amount: 999999},
        ]);
        if (fixture.mutations.length === 1) return json(route, {ok: false}, 502);
        assert.equal(body.request_id, fixture.mutations[0].request_id);
    } else if (body.action === "ban") {
        player.banned = true;
        player.online = false;
    } else if (body.action === "delete") fixture.players = [other];
    else assert.fail("Unexpected administrative action");
    return json(route, {ok: true});
});

function navigate(label) {
    return Promise.all([page.waitForNavigation(), page.locator(".admin-nav").getByRole("link", {name: label, exact: true}).click()]);
}

async function screenshot(name) {
    if (!process.argv.includes("--screenshots")) return;
    await mkdir(screenshots, {recursive: true});
    await page.screenshot({path: fileURLToPath(new URL(name, screenshots))});
}

try {
    await page.goto(origin + prefix);
    await page.getByRole("heading", {name: "Вход администратора"}).waitFor();
    await page.getByLabel("Пароль").fill("incorrect-fixture");
    await page.getByLabel("Одноразовый код").fill("123456");
    await page.getByRole("button", {name: "Войти", exact: true}).click();
    await page.getByText("Проверьте логин, пароль", {exact: false}).waitFor();
    await page.getByLabel("Пароль").fill("fixture-password");
    await page.getByLabel("Одноразовый код").fill("123456");
    await page.getByRole("button", {name: "Войти", exact: true}).click();
    await page.getByRole("heading", {name: "Серверные ауры"}).waitFor();
    assert.equal(await page.getByRole("link", {name: /Техобслуживание/}).getAttribute("href"), "settings/#maintenance");
    assert.equal(await page.evaluate(() => document.cookie), "");
    assert.equal(await page.evaluate(() => sessionStorage.length + localStorage.length), 0);

    await navigate("Журнал");
    await page.getByRole("cell", {name, exact: true}).waitFor();
    assert.equal(await page.getByText("Регистрации по e-mail за день").count(), 1);
    assert.equal(await page.getByText("Аккаунты с e-mail").count(), 1);
    assert.equal(await page.locator("#new-accounts-day").textContent(), "0");
    assert.equal(await page.locator("#new-accounts-total").textContent(), "7");
    assert.equal(await page.locator("#game-entries-day").textContent(), "8");
    assert.match(await page.locator("time").textContent(), /11:01:00/);
    await screenshot("logs-desktop.png");
    await page.getByRole("button", {name: "Следующая →"}).click();
    await page.getByText("Страница 2 из 2").waitFor();

    await navigate("Ауры");
    await page.getByText("Настройки загружены.").waitFor();
    await page.getByRole("button", {name: "Загрузить шаблон из 6 аур"}).click();
    await page.getByRole("button", {name: "Проверить расписание"}).click();
    await page.getByRole("button", {name: "Сохранить расписание"}).click();
    await page.getByText("Расписание сохранено и подтверждено.").waitFor();
    assert.equal(JSON.parse(fixture.aura.value).schedule.length, 6);

    await navigate("Игроки");
    await page.getByText(name, {exact: true}).waitFor();
    await screenshot("players-desktop.png");
    await page.setViewportSize({width: 390, height: 844});
    await screenshot("players-mobile.png");
    assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth), true);
    await page.getByLabel("Статус", {exact: true}).selectOption("offline");
    await page.getByText("Проводник", {exact: true}).waitFor();
    assert.equal(await page.getByText(name, {exact: true}).count(), 0);
    await page.getByLabel("Статус", {exact: true}).selectOption("online");
    await page.getByLabel("Никнейм, логин или email").fill("miner");
    await page.getByRole("button", {name: "Найти"}).click();
    await page.getByRole("button", {name: "Выдать приз"}).click();
    const prize = page.getByRole("dialog", {name: "Выдать приз"});
    await prize.getByLabel("Приз", {exact: true}).selectOption("gold");
    const resourceAmount = prize.getByLabel("Количество").first();
    assert.equal(await resourceAmount.getAttribute("max"), "999999");
    await resourceAmount.fill("1000000");
    assert.equal(await resourceAmount.evaluate(input => input.validity.rangeOverflow), true);
    await resourceAmount.fill("999999");
    await prize.getByRole("button", {name: "Добавить вложение"}).click();
    await prize.getByLabel("Тип", {exact: true}).last().selectOption("item");
    assert.equal(await prize.getByLabel("Количество").last().getAttribute("max"), "9999");
    await prize.getByLabel("Приз", {exact: true}).last().selectOption({label: "Каска шахтёра · ТИР-2"});
    await screenshot("prize-mobile.png");
    await prize.getByRole("button", {name: "Отправить на почту"}).click();
    await prize.getByText("Сервер не подтвердил запрос.", {exact: false}).waitFor();
    await prize.getByRole("button", {name: "Отправить на почту"}).click();
    await page.getByText("Приз отправлен", {exact: false}).waitFor();

    await page.getByRole("button", {name: "Забанить"}).click();
    const ban = page.getByRole("dialog", {name: "Забанить"});
    await ban.getByRole("button", {name: "Отмена"}).click();
    assert.equal(fixture.mutations.length, 2);
    await page.getByRole("button", {name: "Забанить"}).click();
    await ban.getByRole("button", {name: "Забанить"}).click();
    await page.getByText("Игрок заблокирован", {exact: false}).waitFor();
    await page.getByLabel("Статус", {exact: true}).selectOption("all");
    await page.getByText("Забанен", {exact: true}).waitFor();
    await page.getByRole("button", {name: "Удалить аккаунт"}).click();
    await page.getByRole("dialog", {name: "Удалить аккаунт"}).getByRole("button", {name: "Удалить аккаунт"}).click();
    await page.getByText("Игроки не найдены.").waitFor();

    await navigate("Настройки");
    const maintenance = page.getByRole("region", {name: "Техобслуживание"});
    const maintenanceState = maintenance.locator("#maintenance-state");
    const maintenanceSchedule = maintenance.getByRole("button", {name: "Запланировать отключение"});
    const maintenanceDelay = maintenance.getByLabel("Отключить через, мин");
    const maintenanceDuration = maintenance.getByLabel("Продолжительность техработ, мин");
    await maintenanceState.getByText("Игровой сервер открыт", {exact: true}).waitFor();
    assert.equal(await maintenanceDelay.inputValue(), "15");
    assert.equal(await maintenanceDuration.inputValue(), "30");
    await maintenanceDuration.fill("0");
    await maintenanceSchedule.click();
    assert.equal(fixture.maintenanceActions.length, 0);
    await maintenanceDuration.fill("45");
    page.once("dialog", dialog => {
        assert.match(dialog.message(), /15 мин.*45 мин/);
        return dialog.dismiss();
    });
    await maintenanceSchedule.click();
    assert.equal(fixture.maintenanceActions.length, 0);
    page.once("dialog", dialog => dialog.accept());
    await maintenanceSchedule.click();
    await maintenanceNotice("Расписание сохранено.");
    assert.deepEqual(fixture.maintenanceActions[0], {action: "schedule", delay_minutes: 15, duration_minutes: 45});
    assert.match(await maintenance.getByRole("timer").textContent(), /До отключения 15 мин/);
    assert.equal(await maintenanceDelay.isHidden(), true);
    assert.equal(await maintenance.locator("#maintenance-window").isVisible(), true);
    const priorStart = fixture.maintenance.starts_at_unix_ms;
    fixture.supersedeMaintenance = true;
    const cancel = maintenance.getByRole("button", {name: "Отменить отключение"});
    page.once("dialog", dialog => dialog.accept());
    await cancel.click();
    await maintenanceNotice("Расписание изменилось.", false);
    assert.deepEqual(fixture.maintenanceActions[1], {action: "cancel", starts_at_unix_ms: priorStart});
    const currentStart = new Date(fixture.maintenance.starts_at_unix_ms).toISOString();
    await page.waitForFunction(time => document.querySelector("#maintenance-start").dateTime === time, currentStart);
    page.once("dialog", dialog => dialog.accept());
    await cancel.click();
    await maintenanceNotice("Игровой сервер открыт.");

    await maintenanceDelay.fill("0");
    await maintenanceDuration.fill("1");
    page.once("dialog", dialog => {
        assert.match(dialog.message(), /закроется сразу/);
        return dialog.accept();
    });
    await maintenanceSchedule.click();
    await maintenanceState.getByText("Идут технические работы", {exact: true}).waitFor();
    assert.match(await maintenance.getByRole("timer").textContent(), /До открытия по плану/);
    fixture.maintenanceUnhealthy = true;
    const reopen = maintenance.getByRole("button", {name: "Открыть сервер сейчас"});
    page.once("dialog", dialog => dialog.accept());
    await reopen.click();
    await maintenanceNotice("Сервер пока не готов", false);
    assert.equal(fixture.maintenance.state, "active");
    fixture.maintenanceUnhealthy = false;
    page.once("dialog", dialog => dialog.accept());
    await reopen.click();
    await maintenanceNotice("Игровой сервер открыт.");

    async function maintenanceNotice(text, exact = true) {
        await maintenance.locator("#maintenance-notice").getByText(text, {exact}).waitFor();
    }
    const cost = page.getByLabel("Входной взнос");
    await cost.waitFor();
    assert.equal(await cost.inputValue(), "500");
    const save = page.getByRole("button", {name: "Сохранить", exact: true});
    assert.equal(await save.isDisabled(), true);
    const fixedWidth = page.getByLabel("Ширина поля");
    assert.equal(await fixedWidth.isDisabled(), true);
    const compatibility = page.getByLabel("Совместимость клиента");
    assert.equal(await compatibility.isDisabled(), true);
    assert.equal(await compatibility.isChecked(), true);
    const search = page.getByLabel("Найти настройку");
    await search.fill("bots.name_source");
    assert.equal(await page.getByLabel("Имена ботов").isVisible(), true);
    assert.equal(await cost.isVisible(), false);
    await search.fill("Автоматические соперники");
    assert.equal(await page.getByLabel("Добавлять ботов").isVisible(), true);
    assert.equal(await fixedWidth.isVisible(), true);
    await search.fill("обновления клиента");
    assert.equal(await fixedWidth.isVisible(), true);
    assert.equal(await page.getByLabel("Добавлять ботов").isVisible(), false);
    await search.fill("неизвестная настройка");
    await page.getByText("Настройки не найдены.", {exact: true}).waitFor();
    await search.fill("");
    await cost.fill("0");
    await search.fill("Имена ботов");
    await search.press("Enter");
    assert.equal(settingsWrites, 0);
    await save.click();
    assert.equal(await search.inputValue(), "");
    assert.equal(settingsWrites, 0);
    assert.equal(await cost.isVisible(), true);
    await cost.fill("500");
    assert.equal(await save.isDisabled(), true);
    await page.getByLabel("Добавлять ботов").uncheck();
    await page.locator(".setting-row").filter({has: page.getByLabel("Добавлять ботов")})
        .getByRole("button", {name: "По умолчанию"}).click();
    assert.equal(await page.getByLabel("Добавлять ботов").isChecked(), true);
    assert.equal(await save.isDisabled(), true);
    async function changeSettings() {
        await cost.fill("650");
        await page.getByLabel("Полуфинал").selectOption({label: "1 ряд"});
        await page.getByLabel("Финал", {exact: true}).selectOption({label: "2 ряда"});
        await page.getByLabel("Добавлять ботов").uncheck();
        await page.getByLabel("Имена ботов").selectOption({label: "Каталог"});
        await page.getByLabel("Политика подбора").selectOption({label: "Последовательный"});
        await page.getByLabel("Сообщение сервера").fill(largeMessage);
        await fixedWidth.evaluate(input => { input.value = "7"; });
        await cost.dispatchEvent("input");
        assert.equal(await fixedWidth.isDisabled(), true);
        assert.equal(await compatibility.isDisabled(), true);
    }
    await changeSettings();
    await save.click();
    await page.getByText("Настройки уже изменились.", {exact: false}).waitFor();
    assert.equal(await cost.inputValue(), "650");
    assert.equal(await page.getByLabel("Добавлять ботов").isChecked(), false);
    assert.equal(await fixedWidth.isDisabled(), true);
    assert.equal(settings.sections[0].fields[0].value, 500);
    assert.equal(settings.sections[1].fields[0].value, true);
    page.once("dialog", dialog => dialog.accept());
    await page.getByRole("button", {name: "Загрузить заново"}).click();
    await page.waitForFunction(() => document.querySelector("#settings-form input[type=number]")?.value === "500");
    await changeSettings();
    await save.click();
    await page.getByText("Настройки сохранены.").waitFor();
    assert.equal(await save.isDisabled(), true);
    assert.equal(await page.getByLabel("Добавлять ботов").isChecked(), false);
    assert.equal(settings.sections[1].fields[0].value, false);
    assert.equal(settings.sections[1].fields[1].value, "catalog");
    assert.equal(settings.sections[1].fields[2].value, 0);
    assert.equal(settings.sections[1].fields[3].value, 6);
    assert.equal(await fixedWidth.isDisabled(), true);
    assert.equal(await compatibility.isDisabled(), true);
    assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth), true);
    await screenshot("settings-mobile.png");
    await page.setViewportSize({width: 1366, height: 850});
    await screenshot("settings-desktop.png");
    await page.getByRole("button", {name: "Выйти", exact: true}).click();
    await page.getByText("Сеанс завершён.", {exact: true}).waitFor();
    await navigate("Журнал");
    await page.getByRole("heading", {name: "Вход администратора"}).waitFor();
    assert.equal(await page.locator("#admin-content").isHidden(), true);
    assert.deepEqual(fixture.visits, ["", "log/", "aura/", "players/", "settings/", "log/"]);
    assert.equal(fixture.logins, 2);
    assert.deepEqual(errors, []);
    console.log("PASS local admin authentication, log, aura, player actions, maintenance schedule/cancel/reopen and validated settings save with conflict handling");
} finally {
    await browser.close();
}
