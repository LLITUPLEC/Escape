/** Generate the Relic definitions for Nakama and Unity from one set of costs. */
const fs = require("node:fs");
const path = require("node:path");
const crypto = require("node:crypto");
const root = path.resolve(__dirname, "..", "..", "..");
const data = path.join(root, "Server", "nakama", "data");
const unity = path.join(root, "Assets", "_Project", "Data", "Character", "Items");
const icons = path.join(root, "Assets", "_Project", "Resources", "Expedition", "ItemIcons");
const family = {
    capacitor: {
        name: "Конденсатор", powers: [5, 10, 15, 30],
        description: power => "Если камни или способность принесли ману, в конце хода получите ещё " + power + " маны. Один бонус на весь ход, включая каскады.",
    },
    bastion: {
        name: "Печать бастиона", powers: [10, 15, 25, 40],
        description: power => "Весь получаемый урон после учёта брони уменьшается на " + power + "%.",
    },
    echo: {
        name: "Эхо жизни", powers: [20, 30, 40, 80],
        description: power => "Если за ход получено лечение, оно усиливается на " + power + "% один раз за весь ход, включая каскады.",
    },
};
const qualities = [
    { key: "green", numeral: "I", quality: "normal", ore: 1800, gold: 1500, ingot: "ingot_green", ingots: 45, minutes: 720, tesseracts: 0, color: "0.25,0.72,0.32", blueprint: "ce99ab9000f77784489a4cffa7bf3876" },
    { key: "blue", numeral: "II", quality: "rare", ore: 4200, gold: 3600, ingot: "ingot_blue", ingots: 90, minutes: 960, tesseracts: 0, color: "0.28,0.48,0.95", blueprint: "a54c4697d60bd4544b29b946f71c89f3" },
    { key: "purple", numeral: "III", quality: "epic", ore: 8000, gold: 6500, ingot: "ingot_purple", ingots: 160, minutes: 1440, tesseracts: 0, color: "0.62,0.28,0.88", blueprint: "7d658a37e9d3c8143945c0cf4a7f5afa" },
    { key: "gold", numeral: "IV", quality: "legendary", ore: 14000, gold: 12000, ingot: "ingot_purple", ingots: 100, minutes: 2880, tesseracts: 1, color: "0.95,0.72,0.22", blueprint: "2d69f9fcd6ec0a14aa6b031ce096af1f" },
];
const equipmentId = (name, rarity) => "relic_" + name + "_" + rarity;
const recipeId = (name, rarity) => "recipe_" + equipmentId(name, rarity);

function definitions() {
    const items = {};
    for (const [name, effect] of Object.entries(family)) {
        for (const [level, rarity] of qualities.entries()) {
            const id = equipmentId(name, rarity.key);
            const recipe = recipeId(name, rarity.key);
            items[id] = {
                kind: "equipment", slot: "Relic", tier: 1, quality: rarity.quality,
                relic_effect: name, relic_power: effect.powers[level],
                craft_recipe_id: recipe, craft_ore: rarity.ore, craft_gold: rarity.gold,
                craft_ingot_def: rarity.ingot, craft_ingot_n: rarity.ingots,
                craft_tesseract_n: rarity.tesseracts,
                craft_item_id: level === 0 ? "" : equipmentId(name, qualities[level - 1].key),
                craft_minutes: rarity.minutes, sale_price: [300, 700, 1300, 2500][level],
            };
            items[recipe] = { kind: "recipe", recipe_slot: "Relic", tier: 1, quality: rarity.quality, max_stack: 1, sale_price: 0 };
        }
    }
    return items;
}

function updateDefinitions(file, definitions) {
    const original = fs.readFileSync(file, "utf8");
    const parsed = JSON.parse(original.replace(/^\uFEFF/, ""));
    const newEntries = {};
    for (const [id, def] of Object.entries(definitions)) {
        if (!Object.hasOwn(parsed.items, id)) newEntries[id] = def;
        else if (JSON.stringify(parsed.items[id]) !== JSON.stringify(def)) throw new Error("Existing definition differs: " + id);
    }
    if (!Object.keys(newEntries).length) return;
    const eol = original.includes("\r\n") ? "\r\n" : "\n";
    const start = /"items": \{(?:\r?\n)?/.exec(original);
    if (!start) throw new Error("Unrecognized catalog layout: " + file);
    const insertAt = start.index + start[0].length;
    const content = start[0].endsWith("\n")
        ? JSON.stringify(newEntries, null, 2).split("\n").slice(1, -1).map(line => "  " + line).join(eol) + "," + eol
        : JSON.stringify(newEntries).slice(1, -1) + ",";
    fs.writeFileSync(file, original.slice(0, insertAt) + content + original.slice(insertAt), "utf8");
}

function guidFor(id) {
    return crypto.createHash("sha256").update("escape:item:" + id).digest("hex").slice(0, 32);
}

function createOrCheck(file, contents) {
    if (!fs.existsSync(file)) fs.writeFileSync(file, contents, "utf8");
    else if (fs.readFileSync(file, "utf8").replaceAll("\r\n", "\n") !== contents)
        throw new Error("Existing generated asset differs: " + file);
}

function relicSpriteGuid(familyId, rarity) {
    const icon = "relic_" + familyId + (rarity === "green" ? "" : "_" + rarity) + ".png";
    if (!fs.existsSync(path.join(icons, icon))) throw new Error("Missing relic icon: " + icon);
    const meta = fs.readFileSync(path.join(icons, icon + ".meta"), "utf8");
    const guid = /^guid: ([a-f0-9]{32})\r?$/m.exec(meta);
    if (!guid) throw new Error("Missing sprite GUID: " + icon);
    return guid[1];
}

function writeUnity(items) {
    const guids = [];
    for (const [key, effect] of Object.entries(family)) {
        for (const [index, rarity] of qualities.entries()) {
            const item = equipmentId(key, rarity.key);
            for (const id of [item, recipeId(key, rarity.key)]) {
                const def = items[id];
                const isRecipe = def.kind === "recipe";
                const guid = guidFor(id);
                const [r, g, b] = rarity.color.split(",");
                const relicName = effect.name + " " + rarity.numeral;
                const name = isRecipe ? "Рецепт «" + relicName + "»" : relicName;
                const description = isRecipe
                    ? "Чертёж для реликвии «" + relicName + "». Изучите его, чтобы открыть изготовление в мастерской."
                    : effect.description(effect.powers[index]) + " Работает в PvE и дуэли с экипировкой.";
                const yaml = [
                    "%YAML 1.1", "%TAG !u! tag:unity3d.com,2011:", "--- !u!114 &11400000", "MonoBehaviour:",
                    "  m_ObjectHideFlags: 0", "  m_CorrespondingSourceObject: {fileID: 0}", "  m_PrefabInstance: {fileID: 0}",
                    "  m_PrefabAsset: {fileID: 0}", "  m_GameObject: {fileID: 0}", "  m_Enabled: 1", "  m_EditorHideFlags: 0",
                    "  m_Script: {fileID: 11500000, guid: d1fddd765c599ff49b3b5ac00ac799ab, type: 3}", "  m_Name: " + id,
                    "  m_EditorClassIdentifier: Assembly-CSharp::Project.Character.ItemDefinition", "  itemId: " + id,
                    "  displayName: " + JSON.stringify(name), "  colorDisplayName: {r: " + r + ", g: " + g + ", b: " + b + ", a: 1}",
                    "  description: " + JSON.stringify(description), "  kind: " + (isRecipe ? 2 : 0),
                    "  maxStack: 1", "  tier: 1", "  quality: " + index, "  recipeTargetSlot: " + (isRecipe ? 8 : 0),
                    "  craftRecipeId: " + (def.craft_recipe_id || '""'), "  craftOre: " + (def.craft_ore || 0),
                    "  craftGold: " + (def.craft_gold || 0), "  craftIngotDef: " + (def.craft_ingot_def || '""'),
                    "  craftIngotN: " + (def.craft_ingot_n || 0), "  craftTesseractN: " + (def.craft_tesseract_n || 0),
                    "  craftItemId: " + (def.craft_item_id || '""'), "  craftMinutes: " + (def.craft_minutes || 0),
                    "  salePrice: " + def.sale_price, "  icon: {fileID: 21300000, guid: " + (isRecipe ? rarity.blueprint : relicSpriteGuid(key, rarity.key)) + ", type: 3}",
                    "  equippable: " + (isRecipe ? 0 : 1), "  slot: " + (isRecipe ? 0 : 8),
                    "  modifiers: []", "  hp: 0", "  damage: 0", "  armor: 0", "  healing: 0", "  critChance: 0", "",
                ].join("\n");
                createOrCheck(path.join(unity, id + ".asset"), yaml);
                createOrCheck(path.join(unity, id + ".asset.meta"),
                    "fileFormatVersion: 2\nguid: " + guid + "\nNativeFormatImporter:\n  externalObjects: {}\n  mainObjectFileID: 11400000\n  userData:\n  assetBundleName:\n  assetBundleVariant:\n");
                guids.push(guid);
            }
        }
    }
    const clientCatalog = path.join(unity, "MainItemCatalog.asset");
    const current = fs.readFileSync(clientCatalog, "utf8");
    const eol = current.includes("\r\n") ? "\r\n" : "\n";
    const entries = guids.map(guid => "  - {fileID: 11400000, guid: " + guid + ", type: 2}")
        .filter(line => !current.includes(line));
    if (entries.length) fs.writeFileSync(clientCatalog, current.trimEnd() + eol + entries.join(eol) + eol, "utf8");
}

if (require.main === module) {
    const items = definitions();
    for (const file of ["duel_match3_item_defs.json", "duel_match3_item_catalog.example.json"])
        updateDefinitions(path.join(data, file), items);
    writeUnity(items);
    process.stdout.write("Checked " + Object.keys(items).length + " relic definitions and Unity assets.\n");
}

module.exports = definitions;
