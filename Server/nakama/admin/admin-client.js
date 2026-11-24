const prefix = "/escape-admin/";
const paths = {login: "login", session: "session", logout: "logout", data: "data", aura: "aura", maintenance: "maintenance"};
const sections = {
    home: ["Обзор", ""], aura: ["Ауры", "aura/"], log: ["Журнал", "log/"],
    players: ["Игроки", "players/"], settings: ["Настройки", "settings/"],
};

export class AdminError extends Error {
    constructor(code, status = 0) {
        super(code);
        this.code = code;
        this.status = status;
    }
}

async function send(endpoint, {method = "GET", body, signal} = {}) {
    if (!Object.hasOwn(paths, endpoint)) throw new AdminError("invalid_endpoint");
    const headers = {Accept: "application/json"};
    if (method !== "GET") headers["Content-Type"] = "application/json";
    const timeout = AbortSignal.timeout(15000);
    try {
        return await fetch(prefix + "api/" + paths[endpoint], {
            method,
            headers,
            body: body === undefined ? undefined : JSON.stringify(body),
            credentials: "same-origin", mode: "same-origin", redirect: "error", cache: "no-store",
            referrerPolicy: "no-referrer", signal: signal ? AbortSignal.any([signal, timeout]) : timeout,
        });
    } catch {
        throw new AdminError(signal?.aborted ? "cancelled" : "connection");
    }
}

async function json(endpoint, options) {
    const response = await send(endpoint, options);
    let data;
    try { data = await response.json(); }
    catch {
        if (response.ok) throw new AdminError("invalid_response", response.status);
    }
    if (response.ok && data?.ok === true) return data;
    throw new AdminError(data?.err || data?.message || "request_failed", response.status);
}

export function el(tag, className = "", text = "") {
    const element = document.createElement(tag);
    if (className) element.className = className;
    if (text) element.textContent = text;
    return element;
}

export function setNotice(element, text = "", kind = "") {
    element.textContent = text;
    element.classList.toggle("error", kind === "error");
    element.classList.toggle("success", kind === "success");
    element.hidden = !text;
}

export function describeError(error) {
    if (error.status === 401) return "Сеанс завершён. Войдите снова.";
    if (error.status === 403) return "Недостаточно прав администратора.";
    if (error.status === 429) return "Слишком много запросов. Повторите чуть позже.";
    if (error.code === "connection") return "Не удалось получить ответ сервера. Проверьте соединение.";
    if (error.code === "user_not_found") return "Аккаунт уже не найден. Обновите список игроков.";
    if (error.code === "unknown_item") return "Предмет изменился в каталоге. Откройте окно выдачи заново.";
    if (error.code === "mail_delivery_deferred") return "Сервер пока не подтвердил доставку. Повторите отправку.";
    if (error.code === "settings_conflict") return "Настройки уже изменились. Обновите значения перед сохранением.";
    if (error.code === "maintenance_conflict") return "Расписание изменилось. Проверьте текущее состояние и повторите действие.";
    if (error.code === "maintenance_already_planned") return "На сервере уже запланированы или идут техработы.";
    if (error.code === "maintenance_busy") return "Идёт серверное развёртывание. Повторите действие после его окончания.";
    if (error.code === "maintenance_unavailable") return "Сервер пока не готов выполнить действие. Повторите позже.";
    if (error.code === "invalid_maintenance") return "Укажите целые минуты. Задержка от 0 до 1440, продолжительность от 1 до 1440.";
    if (error.code === "bad_settings") return "Проверьте допустимые значения и шаг изменения.";
    if (error.code === "bad_bot_fill_interval") return "Минимальное ожидание бота не может быть больше максимального.";
    if (error.code === "bad_bot_think_interval") return "Минимальная задержка хода бота не может быть больше максимальной.";
    if (error.code === "bad_bot_survival_interval") return "Порог перехода бота к выживанию должен быть ниже порога выхода.";
    if (error.code === "bad_energy_cap") return "Порог восстановления не может превышать вместимость энергии.";
    if (error.code === "bad_player_crit") return "Сумма базового шанса крита и прибавок за уровни не может превышать 100%.";
    return "Сервер не подтвердил запрос. Повторите попытку.";
}

function buildNavigation(section) {
    const brand = el("a", "admin-brand");
    brand.href = prefix;
    const mark = el("span", "admin-mark", "E");
    mark.setAttribute("aria-hidden", "true");
    const brandText = el("span");
    brandText.append(el("strong", "", "Escape"), el("small", "", "Администрирование"));
    brand.append(mark, brandText);
    const nav = el("nav", "admin-nav");
    nav.setAttribute("aria-label", "Разделы админки");
    for (const [key, [title, path]] of Object.entries(sections)) {
        const link = el("a", "", title);
        link.href = prefix + path;
        if (section === key) link.setAttribute("aria-current", "page");
        nav.append(link);
    }
    return [brand, nav];
}

function buildLogin(container) {
    const feedback = el("p", "notice admin-auth-feedback", "Проверяем сеанс…");
    feedback.tabIndex = -1;
    feedback.setAttribute("role", "status");
    const card = el("section", "card admin-login");
    card.hidden = true;
    card.innerHTML = `
        <h2>Вход администратора</h2>
        <form>
            <label>Логин<input name="username" autocomplete="username" required maxlength="128" value="escape-admin"></label>
            <label>Пароль<input name="password" type="password" autocomplete="current-password" required maxlength="256"></label>
            <label>Одноразовый код<input name="mfa" inputmode="numeric" autocomplete="one-time-code" maxlength="10" required></label>
            <button class="primary" type="submit">Войти</button>
        </form>`;
    container.append(feedback, card);
    return {feedback, card, form: card.querySelector("form")};
}

export class AdminSession {
    constructor(section, {open = () => {}, close = () => {}} = {}) {
        this.open = open;
        this.close = close;
        this.username = "";
        this.revision = 0;
        this.content = document.getElementById("admin-content");
        const sidebar = document.getElementById("admin-sidebar");
        this.account = el("div", "admin-account");
        this.account.hidden = true;
        this.identity = el("p", "muted small");
        this.logout = el("button", "quiet", "Выйти");
        this.logout.type = "button";
        this.account.append(this.identity, this.logout);
        sidebar.append(...buildNavigation(section), this.account);
        this.login = buildLogin(document.getElementById("admin-auth"));
        this.login.form.addEventListener("submit", event => {
            event.preventDefault();
            this.signIn();
        });
        this.logout.addEventListener("click", () => this.signOut());
        window.addEventListener("pageshow", event => {
            if (event.persisted) location.reload();
        });
    }

    async start() {
        try { this.authenticate(await json("session")); }
        catch (error) {
            this.clear(error.status === 401 ? "" : describeError(error), error.status === 401 ? "" : "error");
        }
    }

    authenticate(identity) {
        if (typeof identity.username !== "string" || !identity.username) throw new AdminError("invalid_response");
        this.username = identity.username;
        this.revision++;
        this.identity.textContent = this.username;
        this.account.hidden = false;
        this.login.card.hidden = true;
        setNotice(this.login.feedback);
        this.content.hidden = false;
        this.open();
    }

    clear(message = "", kind = "") {
        this.username = "";
        this.revision++;
        this.identity.textContent = "";
        this.account.hidden = true;
        this.content.hidden = true;
        this.close();
        this.login.card.hidden = false;
        setNotice(this.login.feedback, message, kind);
    }

    async signIn() {
        const {form, feedback} = this.login;
        const {username, password, mfa} = form.elements;
        const submit = form.querySelector("button");
        if (submit.disabled) return;
        const body = {username: username.value.trim(), password: password.value, mfa: mfa.value.trim()};
        password.value = mfa.value = "";
        submit.disabled = true;
        setNotice(feedback, "Вход…");
        try {
            await json("login", {method: "POST", body});
            this.authenticate(await json("session"));
        } catch (error) {
            let message = describeError(error);
            if (error.code === "mfa_setup_required") message = "Завершите настройку двухфакторной защиты в Nakama Console и войдите снова.";
            if (error.code === "mfa_required") message = "Введите код из приложения-аутентификатора или резервный код.";
            else if ([400, 401, 403].includes(error.status)) message = "Проверьте логин, пароль и одноразовый код, если включена двухфакторная защита.";
            setNotice(feedback, message, "error");
            feedback.focus();
        } finally {
            submit.disabled = false;
        }
    }

    async signOut() {
        this.logout.disabled = true;
        try {
            await json("logout", {method: "POST", body: {}});
            this.clear("Сеанс завершён.");
        } catch (error) {
            if (error.status === 401) this.clear("Сеанс завершён.");
            else setNotice(this.login.feedback, "Выход не подтверждён. " + describeError(error), "error");
        } finally {
            this.logout.disabled = false;
        }
    }

    async authenticatedJson(endpoint, options) {
        if (!this.username) throw new AdminError("session_changed", 401);
        const revision = this.revision;
        try {
            const result = await json(endpoint, options);
            if (revision !== this.revision) throw new AdminError("session_changed");
            return result;
        } catch (error) {
            if (error.status === 401 && revision === this.revision) this.clear(describeError(error), "error");
            throw error;
        }
    }

    data(body, signal) {
        return this.authenticatedJson("data", {method: "POST", body, signal});
    }

    maintenance(body, signal) {
        return this.authenticatedJson("maintenance", {method: body === undefined ? "GET" : "POST", body, signal});
    }

    async aura(method, body, signal) {
        const revision = this.revision;
        const response = await send("aura", {method, body, signal});
        if ([401, 403].includes(response.status) && this.username && revision === this.revision) this.clear("Сеанс завершён. Войдите снова.", "error");
        return response;
    }
}
