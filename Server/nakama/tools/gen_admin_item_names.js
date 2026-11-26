/** Export the authored Unity item labels for the admin prize catalog. */
const fs = require("node:fs");
const path = require("node:path");

const nakama = path.resolve(__dirname, "..");
const project = path.resolve(nakama, "../..");
const assets = path.join(project, "Assets/_Project/Data/Character/Items");
const {items} = require("../data/duel_match3_item_defs.json");
const target = path.join(nakama, "modules/duel_escape_admin_item_names.lua");

function label(id) {
    const asset = fs.readFileSync(path.join(assets, id + ".asset"), "utf8");
    const assetId = asset.match(/^  itemId:[ \t]*(\S+)\s*$/m)?.[1];
    const value = asset.match(/^  displayName:[ \t]*([^\r\n]*)$/m)?.[1].trim();
    const name = value?.startsWith('"') ? JSON.parse(value) : value;
    if (assetId !== id || !name || name === id || /[\u0000-\u001f]/.test(name))
        throw new Error("Missing authored item label for " + id);
    return name;
}

const rows = Object.keys(items).sort().map(id => `  [${JSON.stringify(id)}] = ${JSON.stringify(label(id))},`);
const output = ["-- Generated from the Unity ItemDefinition assets by tools/gen_admin_item_names.js.",
    "return {", ...rows, "}", ""].join("\n");
if (process.argv.includes("--check")) {
    if (fs.readFileSync(target, "utf8").replaceAll("\r\n", "\n") !== output)
        throw new Error("Admin item labels are out of date. Run tools/gen_admin_item_names.js.");
} else {
    fs.writeFileSync(target, output);
}
