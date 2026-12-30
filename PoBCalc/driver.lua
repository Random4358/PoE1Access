-- Runs Path of Building without its window and writes its main numbers to POBCALC_OUT as
-- "key=value" lines. After Path of Building's own HeadlessWrapper.lua (MIT, Copyright (c) 2016
-- David Gowor; see LICENSE-PathOfBuilding.txt).
--
-- It stays open: a command a line on its input, each answered on its output with lines that begin
-- with "@" (Path of Building prints lines of its own) and end with "@END":
--   open <tab> build file <tab> character or build <tab> file of the choices made in the mod's menu
--   set <tab> option <tab> value
--   save <tab> file: the build as it is now, written there
--   more <tab> line: what is behind it (a breakdown, a power report)
-- "@K key value" are the main numbers, "@N ..." the program's pages as a menu (see node()).
-- It ends when its input does, so also when the mod ends. Nothing is ever written in Path of
-- Building's folder.

local out = io.stdout
out:setvbuf("full")
local function say(l) out:write("@", l, "\n") end
local function put(k, v) say("K\t" .. k .. "\t" .. (tostring(v):gsub("[\r\n\t]", " "))) end

-- A headless run must not take Path of Building's first-run update, nor write anything there: it
-- keeps the timeless jewels' unpacked data as files, which came out empty here and which Path of
-- Building itself would then have read (30 Dec 2026).
local l_open = io.open
io.open = function(name, mode)
	if name == "first.run" or (mode and mode:find("[wa+]")) then return nil, "not written by PoE1Access" end
	return l_open(name, mode)
end

arg = arg or { }
assert(loadstring(PobRead(POBCALC_DIR .. "/_SimpleGraphic.def.lua"), "=SimpleGraphic"))()
Inflate, Deflate = PobInflate, PobDeflate
-- What it would open in a browser or put on the clipboard is given to the mod, for the clipboard.
local function give(text) if text and text ~= "" then put("copy", (tostring(text):gsub("\r", ""):gsub("\n", "\\n"))) end end
OpenURL, Copy = give, give
function GetVirtualScreenSize() return 1920, 1080 end
__callbackTable__ = { }
function runCallback(name, ...)
	if __callbackTable__[name] then return __callbackTable__[name](...)
	elseif __mainObject__ and __mainObject__[name] then return __mainObject__[name](__mainObject__, ...) end
end
local l_require = require
function require(name)
	if name == "lcurl.safe" then return end
	return l_require(name)
end
package.path = "./lua/?.lua;./lua/?/init.lua;" .. package.path
package.cpath = "./?.dll;" .. package.cpath

dofile("Launch.lua")
__mainObject__.continuousIntegrationMode = os.getenv("CI")
runCallback("OnInit")
runCallback("OnFrame")
if __mainObject__.promptMsg then put("error", __mainObject__.promptMsg) say("END") out:flush() return end

local function readFile(path)
	return (assert(PobRead(path), "no file"):gsub("\r\n", "\n"))
end

local function load(text)
	__mainObject__.main:SetMode("BUILD", false, "", text)
	runCallback("OnFrame")
	return __mainObject__.main.modes["BUILD"]
end

local keys = { "FullDPS", "CombinedDPS", "TotalDPS", "TotalDot", "Speed", "HitChance", "CritChance",
	"Life", "LifeUnreserved", "EnergyShield", "Mana", "ManaUnreserved", "Armour", "Evasion",
	"FireResist", "ColdResist", "LightningResist", "ChaosResist", "BlockChance", "SpellBlockChance",
	"TotalEHP", "PhysicalMaximumHitTaken", "FireMaximumHitTaken", "ColdMaximumHitTaken",
	"LightningMaximumHitTaken", "ChaosMaximumHitTaken", "LifeRegenRecovery", "MovementSpeedMod",
	"Str", "Dex", "Int", "ReqStr", "ReqDex", "ReqInt" }


local function strip(t)
	t = tostring(t or ""):gsub("%^x%x%x%x%x%x%x", " "):gsub("%^%d", " "):gsub("%s*[\r\n]+%s*", ". "):gsub("%s+", " ")
	return (t:gsub("^[%s.]+", ""):gsub("%s+$", ""):gsub(" ([:,%)])", "%1"):gsub("%( ", "("):gsub("%.%. ", ". "):gsub(":%. ", ": "))
end

local function recalc(build)
	build.buildFlag = true
	runCallback("OnFrame")
end

-- ---- Which skill ----
-- The program itself keeps whatever skill was picked in its window. Here nobody has: first the one
-- chosen in the mod's menu, then the followed build's ("hints"), then the one that does the most
-- damage and is not for moving about. The biggest group of gems was taken until 30 Dec 2026, which
-- gave Leap Slam for a Static Strike character.

local function skillsOf(build)
	local all, count = { }, { }
	for gi, grp in ipairs(build.skillsTab.socketGroupList) do
		if grp.enabled and grp.slotEnabled ~= false then
			for si, sk in ipairs(grp.displaySkillList or { }) do
				local name = sk.activeEffect and sk.activeEffect.grantedEffect and sk.activeEffect.grantedEffect.name
				if name then
					count[name] = (count[name] or 0) + 1
					local types = sk.skillTypes or sk.activeEffect.grantedEffect.skillTypes or { }
					all[#all + 1] = { group = gi, skill = si, name = name, key = name .. (count[name] > 1 and "#" .. count[name] or ""),
						slot = grp.slot, moves = types[SkillType.Movement] or types[SkillType.Travel] or types[SkillType.Blink] }
				end
			end
		end
	end
	return all
end

local function pick(build, s)
	build.mainSocketGroup = s.group
	build.skillsTab.socketGroupList[s.group].mainActiveSkill = s.skill
	recalc(build)
end

local function damage(build)
	local env = build.calcsTab.mainEnv
	local o = env.minion and env.minion.output or env.player.output
	return math.max(o.CombinedDPS or 0, env.player.output.CombinedDPS or 0)
end

local function chooseSkill(build, chosen, hints, keep)
	local all = skillsOf(build)
	if chosen and chosen ~= "" then
		for _, s in ipairs(all) do if s.key == chosen then pick(build, s) return "chosen" end end
	end
	for _, h in ipairs(hints) do
		for _, s in ipairs(all) do
			if s.name:lower() == h:lower() then pick(build, s) if damage(build) > 0 then return "build" end end
		end
	end
	if keep then return "saved" end
	local best, most
	for _, s in ipairs(all) do
		pick(build, s)
		local d = damage(build) * (s.moves and 0.001 or 1)
		if not best or d > most then best, most = s, d end
	end
	if best then pick(build, best) end
	return "best"
end

-- ---- What was changed in the mod's menu: "id<tab>value" lines, done again on each load ----

local menu = { }        -- id -> function(value), filled as the menu is written
local more = { }        -- id -> function(), writes what is behind a line
local writeMenu

local function choicesOf(path)
	local list = { }
	for line in ((path and path ~= "" and PobRead(path)) or ""):gmatch("[^\r\n]+") do
		local id, v = line:match("^([^\t]+)\t(.*)$")
		if id then list[#list + 1] = { id = id, value = v } end
	end
	return list
end

local function sameTitle(sets, order, title)
	for _, id in ipairs(order) do if sets[id] and sets[id].title == title then return id end end
end

-- The game gives a modifier of two parts as one line ("10% increased Armour 6% increased Stun and
-- Block Recovery"), which Path of Building understands neither part of: parted where the first half
-- is a whole modifier to it.
local function whole(line)
	local ok, list, extra = pcall(modLib.parseMod, line)
	return ok and list and not (extra and extra:find("%S"))
end
local function parted(line)
	if whole(line) then return { line } end
	for at in line:gmatch("() [%+%-%d%u]") do
		if whole(line:sub(1, at - 1)) then
			local rest = parted(line:sub(at + 1))
			table.insert(rest, 1, line:sub(1, at - 1))
			return rest
		end
	end
	return { line }
end
local function partedItems(xmlText)
	return (xmlText:gsub('(<Item id="%d+">)(.-)(</Item>)', function(a, text, z)
		local lines, implicits, after, at = { }, nil, 0, nil
		for line in text:gmatch("[^\n]+") do
			if implicits == nil then
				implicits = tonumber(line:match("^Implicits: (%d+)$"))
				lines[#lines + 1] = line
				if implicits then at = #lines end
			else
				after = after + 1
				local parts = parted((line:gsub("&apos;", "'"):gsub("&quot;", '"')))
				if after <= tonumber(text:match("Implicits: (%d+)")) then implicits = implicits + #parts - 1 end
				for _, p in ipairs(parts) do lines[#lines + 1] = p end
			end
		end
		if at then lines[at] = "Implicits: " .. implicits end
		return a .. table.concat(lines, "\n") .. z
	end))
end

-- What the game says your life and mana are, against what comes out here: the rest is from what
-- Path of Building is not told of (the Wickerman's parts give life for good), and is added as a
-- group of custom modifiers. A comparison's other versions get what the first one got.
local isCharacter = false
local lacks = { }
local function fromTheGame(build, real)
	if real then
		lacks = { }
		local modDB, o = build.calcsTab.mainEnv.player.modDB, build.calcsTab.mainOutput
		for _, k in ipairs({ "Life", "Mana" }) do
			local want, have = tonumber(real:match(k .. "=(%d+)")), o[k]
			if want and have and math.abs(want - have) > 2 and math.abs(want - have) < want * 0.4 then
				lacks[k] = math.floor((want - have) / ((1 + modDB:Sum("INC", nil, k) / 100) * modDB:More(nil, k)) + 0.5)
			end
		end
	end
	local text = { }
	for _, k in ipairs({ "Life", "Mana" }) do
		if lacks[k] and lacks[k] ~= 0 then text[#text + 1] = (lacks[k] > 0 and "+" or "") .. lacks[k] .. " to maximum " .. k end
	end
	if #text == 0 then return end
	local tab = build.configTab
	table.insert(tab.configSets[tab.activeConfigSetId].customModsList, { title = "In the game, but not known here", enabled = true, text = table.concat(text, "\n") })
	tab:BuildModList()
	recalc(build)
end

-- The hits as the game's own skill panel counts them: it leaves out the enemy's armour.
local function panelDamage(build)
	local tab = build.configTab
	local was = tab.input.enemyArmour
	tab.input.enemyArmour = 0
	tab:BuildModList()
	recalc(build)
	local dps = build.calcsTab.mainEnv.player.output.TotalDPS
	tab.input.enemyArmour = was
	tab:BuildModList()
	recalc(build)
	return dps
end

-- One build: loaded (again with its ascendancy for a character), its skill chosen, its settings done.
local function open(xmlText, character, choices)
	if latestTreeVersion then xmlText = xmlText:gsub('treeVersion="LATEST"', 'treeVersion="' .. latestTreeVersion .. '"') end
	local hints = { }
	for h in (xmlText:match("<!%-%-hints:(.-)%-%->") or ""):gmatch("[^|]+") do hints[#hints + 1] = h end
	local asis = xmlText:find("<!--asis-->", 1, true) ~= nil   -- saved from here before
	local keep = asis or xmlText:find("<!--keepskill-->", 1, true) ~= nil
	local real, before = xmlText:match("<!%-%-real:(.-)%-%->"), xmlText:find("<!--asbefore-->", 1, true)
	xmlText = xmlText:gsub("<!%-%-.-%-%->", "")
	if character and not asis then xmlText = partedItems(xmlText) end
	isCharacter = character
	local build = load(xmlText)
	local ascended
	if character and not asis and build.spec and build.spec.tree then
		local nodes = xmlText:match('nodes="([^"]*)"') or ""
		local ascName
		for id in nodes:gmatch("%d+") do
			local n = build.spec.tree.nodes[tonumber(id)]
			if n and n.ascendancyName then ascName = n.ascendancyName break end
		end
		if ascName then
			for cid, cls in pairs(build.spec.tree.classes or { }) do
				for aid, asc in pairs(cls.classes or { }) do
					if asc.name == ascName then
						local text = xmlText:gsub('classId="%d+"', 'classId="' .. tostring(cid) .. '"')
						                    :gsub('ascendClassId="%d+"', 'ascendClassId="' .. tostring(aid) .. '"')
						build = load(text)
						ascended = ascName
					end
				end
			end
		end
	elseif not character and not asis then
		-- The gear and the settings that go with the skill set followed, where they have its name (the
		-- program's own loadouts). A level 12 tree was calculated with level 96 gear until 30 Dec 2026.
		local set = build.skillsTab.skillSets[build.skillsTab.activeSkillSetId]
		local title = set and set.title
		if title then
			local item = sameTitle(build.itemsTab.itemSets, build.itemsTab.itemSetOrderList, title)
			local config = sameTitle(build.configTab.configSets, build.configTab.configSetOrderList, title)
			if item and item ~= build.itemsTab.activeItemSetId then build.itemsTab:SetActiveItemSet(item) end
			if config and config ~= build.configTab.activeConfigSetId then build.configTab:SetActiveConfigSet(config) end
			recalc(build)
		end
	end
	local chosen
	for _, c in ipairs(choices) do if c.id == "main" then chosen = c.value end end
	local why = chooseSkill(build, chosen, hints, keep)
	if character and not asis and (real or before) then fromTheGame(build, real) end
	if #choices > 0 then
		writeMenu(build, true)
		for _, c in ipairs(choices) do
			-- A setting may show only once another is on: the list is made again after each.
			if c.id ~= "main" and menu[c.id] then
				if pcall(menu[c.id], c.value) then recalc(build) writeMenu(build, true) end
			end
		end
	end
	return build, ascended, why
end

local function mainSkillOf(build)
	local grp = build.skillsTab.socketGroupList[build.mainSocketGroup]
	local s = grp and grp.displaySkillList and grp.displaySkillList[grp.mainActiveSkill or 1]
	return s and s.activeEffect and s.activeEffect.grantedEffect and s.activeEffect.grantedEffect.name or nil
end

local function numbers(build, ascended, why)
	local o = build.calcsTab and build.calcsTab.mainOutput
	if not o then error("no calculations") end
	put("ok", 1)
	if ascended then put("Ascendancy", ascended) end
	for _, k in ipairs(keys) do
		if o[k] ~= nil then put(k, o[k]) end
	end
	put("SkillDPS", damage(build))
	put("OverTime", build.calcsTab.mainEnv.player.output.TotalDotDPS or 0)
	if isCharacter then
		local env = build.calcsTab.mainEnv
		local hits = not env.minion and env.player.output.TotalDPS
		if hits and hits > 0 then put("PanelDPS", panelDamage(build)) end
		for k, v in pairs(lacks) do put("Added" .. k, v) end
	end
	local config = build.configTab
	put("EnemyBoss", config.input.enemyIsBoss or "None")
	put("EnemyRare", config.input.conditionEnemyRareOrUnique and 1 or 0)
	put("EnemyLevel", config.enemyLevel or 0)
	put("Level", build.characterLevel or 0)
	put("Why", why)
	local name = mainSkillOf(build)
	if name then put("MainSkill", name) end
	local grp = build.skillsTab.socketGroupList[build.mainSocketGroup]
	for _, s in ipairs(skillsOf(build)) do
		if grp and s.group == build.mainSocketGroup and s.skill == (grp.mainActiveSkill or 1) then put("MainKey", s.key) end
	end
end

-- ---- The program's own pages, as a menu ----
-- "N<tab>depth<tab>id<tab>kind<tab>label<tab>value<tab>explanation<tab>choice=words|choice=words".
-- Kinds: menu, info, more (info with something behind it), check, number, integer (may be below 0),
-- list, do (a button), paste (a text from the clipboard). They are read off the
-- program's own controls, so an option it gets in a later version is here as well.

local showAll = false

local written   -- every line of the pages, for the search over them
local function node(depth, id, kind, label, value, tip, list, act)
	if act then menu[id] = act end
	if written then written[#written + 1] = { depth, id, kind, label, value, tip, list } end
	local function c(t) return (strip(t):gsub("[\t|]", " ")) end
	local l = { }
	for _, x in ipairs(list or { }) do l[#l + 1] = c(x[1]):gsub("=", " ") .. "=" .. c(x[2]) end
	say("N\t" .. depth .. "\t" .. c(id) .. "\t" .. kind .. "\t" .. c(label):gsub(":$", "") .. "\t" .. c(value) .. "\t" .. c(tip) .. "\t" .. table.concat(l, "|"))
end

local function num(v) return tonumber(v) end
local function yes(v) return v == "1" end

local function shown(control)
	local ok, r = pcall(function() return control:IsShown() end)
	return ok and r
end

-- A control's explanation: a text, or what it draws in a tooltip.
local function tipOf(control)
	local ok, t = pcall(function() return control:GetProperty("tooltipText") end)
	if ok and type(t) == "string" and t ~= "" then return t end
	if not control.tooltipFunc then return "" end
	local tip = new("Tooltip"):Tooltip()
	pcall(control.tooltipFunc, tip, "BODY", control.selIndex, control.list and control.list[control.selIndex])
	local lines = { }
	for _, l in ipairs(tip.lines or { }) do if l.text and strip(l.text) ~= "" then lines[#lines + 1] = l.text end end
	return table.concat(lines, "\n")
end

local function dropDown(depth, id, label, control)
	if not control or not control.shown or #control.list == 0 then return end
	local list = { }
	for i, v in ipairs(control.list) do list[i] = { i, type(v) == "table" and v.label or v } end
	node(depth, id, "list", label, control.selIndex, "", list, function(v)
		control.selIndex = num(v)
		control.selFunc(num(v), control.list[num(v)])
	end)
end

local function fullId(gi, grp)
	local name = strip(grp.displayLabel or grp.label or "")
	return "full:" .. (grp.source or grp.slot or "none") .. ":" .. (name ~= "" and name or gi)
end

local function mainSkillMenu(build)
	local c = build.controls
	node(1, "m-main", "menu", "Main skill", mainSkillOf(build))
	local list, now = { { "", "Chosen by itself" } }, ""
	for _, s in ipairs(skillsOf(build)) do
		list[#list + 1] = { s.key, s.name .. (s.slot and ", " .. s.slot or "") }
		if s.group == build.mainSocketGroup and s.skill == (build.skillsTab.socketGroupList[s.group].mainActiveSkill or 1) then now = s.key end
	end
	node(2, "main", "list", "Main skill", now, "The skill whose damage is worked out.", list, function(v)
		for _, s in ipairs(skillsOf(build)) do if s.key == v then pick(build, s) end end
	end)
	dropDown(2, "part", "Skill part", c.mainSkillPart)
	-- The same ticks as on each group's page (gemsMenu), together, for the total of several skills.
	node(2, "m-full", "menu", "Skills counted in Full DPS")
	for gi, grp in ipairs(build.skillsTab.socketGroupList) do
		local name = strip(grp.displayLabel or grp.label or "")
		node(3, fullId(gi, grp), "check", (name ~= "" and name or "Group " .. gi) .. (grp.slot and ", " .. grp.slot or ""),
			grp.includeInFullDPS and 1 or 0, "Its damage is added to Full DPS, the damage of everything ticked together.", nil, function(v)
				grp.includeInFullDPS = yes(v)
				build.skillsTab:ProcessSocketGroup(grp)
			end)
	end
	if c.mainSkillStageCount.shown then node(2, "stages", "number", "Stages", c.mainSkillStageCount.buf, "", nil, function(v) c.mainSkillStageCount:SetText(v, true) end) end
	if c.mainSkillMineCount.shown then node(2, "mines", "number", "Active mines", c.mainSkillMineCount.buf, "", nil, function(v) c.mainSkillMineCount:SetText(v, true) end) end
	if c.mainSkillMinion.shown and type(c.mainSkillMinion.list[1]) == "table" then
		dropDown(2, "minion", "Minion", c.mainSkillMinion)
		dropDown(2, "minionskill", "Minion skill", c.mainSkillMinionSkill)
	end
end

local function statsMenu(build)
	node(1, "m-stats", "menu", "Damage and defences")
	for i, line in ipairs(build.controls.statBox.list) do
		if line[1] or line[2] then node(2, "stat" .. i, "info", line[1] or line[2], line[1] and line[2] or "") end
	end
	for i, w in ipairs(build.controls.warnings.lines or { }) do node(2, "warning" .. i, "info", "Warning", w) end
end

-- ---- Its own windows, from their controls ----

-- A group of controls (a window that has come up, the item editor) in the order they are drawn, each
-- with its label or the one to the left of it.
local function button(depth, id, label, tip, act) node(depth, id, "do", label, "", tip or "", nil, act) end

local function controlsMenu(depth, prefix, controls, want, always, words)
	local list = { }
	for name, c in pairs(controls) do
		if type(c) == "table" and c.IsShown and (not want or want(tostring(name))) and (always and c.shown ~= false or shown(c)) then
			local ok, x, y = pcall(function() return c:GetPos() end)
			list[#list + 1] = { name = tostring(name), c = c, x = ok and tonumber(x) or 0, y = ok and tonumber(y) or 0 }
		end
	end
	table.sort(list, function(a, b) if math.abs(a.y - b.y) > 6 then return a.y < b.y end if a.x ~= b.x then return a.x < b.x end return a.name < b.name end)
	local function prop(c, k) local ok, v = pcall(function() return c:GetProperty(k) end) return ok and v or nil end
	local before, used
	for at, e in ipairs(list) do
		local c, id = e.c, prefix .. e.name
		local class = tostring(c._className)
		local own = words and words[e.name] or strip(prop(c, "label"))
		if class == "LabelControl" then
			if before and not used and strip(before.text) ~= "" then node(depth, before.id, "info", before.text, "") end
			before, used = { text = own, id = id, y = e.y }, false
		else
			local label = own
			local tip = tipOf(c)
			if label == "" and before and not used and math.abs(before.y - e.y) <= 8 then label, used = before.text, true end
			if label == "" and class:find("CheckBox") and tip ~= "" and #tip < 40 then label = tip end
			local after = list[at + 1]
			if label == "" and class:find("CheckBox") and after and after.c._className == "LabelControl" and math.abs(after.y - e.y) <= 8 then label = strip(prop(after.c, "label")) end
			if label == "" then
				label = e.name:gsub("displayItem", ""):gsub("DropDown$", ""):gsub("Drop$", ""):gsub("Edit$", ""):gsub("Check$", "")
				label = label:gsub("(%l)(%u)", "%1 %2"):gsub("(%a)(%d)", "%1 %2"):gsub("(%d)(%a)", "%1 %2")
				label = label:sub(1, 1):upper() .. label:sub(2)
				if tonumber(label) then label = c.list and "List" or class:find("Edit") and "Text" or "Control " .. label end
			end
			if c.list and (class == "DropDownControl" or c.GetRowValue) then
				local rows = { }
				for i, v in ipairs(c.list) do
					if i > 1500 then break end
					local text = type(v) == "table" and v.label or v
					if c.GetRowValue then local ok, t = pcall(function() return c:GetRowValue(1, i, v) end) text = ok and t or text end
					rows[i] = { i, type(text) == "table" and "?" or text }
				end
				if #rows > 0 then
					node(depth, id, "list", own ~= "" and class ~= "DropDownControl" and own or label, c.selIndex or 0, tip, rows, function(v)
						if class == "DropDownControl" then c.selIndex = num(v) if c.selFunc then c.selFunc(num(v), c.list[num(v)]) end
						elseif c.SelectIndex then c:SelectIndex(num(v))
						else c.selIndex, c.selValue = num(v), c.list[num(v)] end
					end)
				end
				if class ~= "DropDownControl" then
					-- What a double click and Delete do there, and the buttons above the list.
					if #rows > 0 and c.OnSelClick then button(depth, id .. ":use", "Take what is selected in " .. label, "", function() assert(c.selValue, "nothing is selected") c:OnSelClick(c.selIndex, c.selValue, true) end) end
					if #rows > 0 and c.OnSelDelete then button(depth, id .. ":delete", "Delete what is selected in " .. label, "", function() assert(c.selValue, "nothing is selected") c:OnSelDelete(c.selIndex, c.selValue) end) end
					if c.controls then controlsMenu(depth, id .. "/", c.controls, function(n) return not tostring(n):find("scroll") end) end
				end
			elseif class:find("Slider") then
				node(depth, id, "number", label, math.floor((c.val or 0) * 100 + 0.5), "0 to 100 percent of the way. " .. tip, nil, function(v)
					c.val = math.max(0, math.min(1, (num(v) or 0) / 100))
					if c.changeFunc then c.changeFunc(c.val) end
				end)
			elseif class:find("CheckBox") then
				node(depth, id, "check", label, c.state and 1 or 0, tip, nil, function(v) c.state = yes(v) if c.changeFunc then c.changeFunc(c.state) end end)
			elseif c.SetText and c.buf then
				local digits = c.filter == "%D" or c.filter == "^%d" or c.filterPattern == "%D"
				node(depth, id, digits and "number" or "paste", label, c.buf, tip, nil, function(v) c:SetText((v:gsub("\\n", "\n")), true) end)
			elseif c.onClick then
				local on = prop(c, "enabled")
				if on ~= false then node(depth, id, "do", label, "", tip, nil, function() c.onClick() end) end
			end
		end
	end
	if before and not used and strip(before.text) ~= "" then node(depth, before.id, "info", before.text, "") end
end

local function windowMenu(build)
	local pop = __mainObject__.main.popups[1]
	if pop then
		local ok, title = pcall(function() return pop:GetProperty("title") end)
		node(1, "m-window", "menu", "Window: " .. strip(ok and title or ""))
		controlsMenu(2, "win:", pop.controls)
		node(2, "win-close", "do", "Close this window", "", "", nil, function() __mainObject__.main:ClosePopup() end)
	end
	local tab = build.itemsTab
	if tab.displayItem then
		node(1, "m-edit", "menu", "Item being made: " .. strip(tab.displayItem.name))
		for _, key in ipairs({ "enchantModLines", "implicitModLines", "explicitModLines" }) do
			for i, l in ipairs(tab.displayItem[key] or { }) do node(2, "editline" .. key .. i, "info", l.line, "") end
		end
		controlsMenu(2, "edit:", tab.controls, function(n) n = tostring(n) return n:find("isplayItem") or n == "craftingSorting" end)
	end
end

-- ---- What was still missing against the program itself (30 Dec 2026) ----

local extra = { }
do
	local main = __mainObject__.main
	-- Its settings file is the installed program's: what is set here lasts while this is open.
	function main:SaveSettings() return true end

	-- A few of a page's controls by name, also when the program would not draw them just now.
	local function some(depth, prefix, controls, names, words)
		local want = { }
		for _, n in ipairs(names) do want[n] = true end
		controlsMenu(depth, prefix, controls, function(n) return want[n] end, true, words)
	end

	-- A list the program works out bit by bit while it draws.
	local function finish(f, ...)
		local co = coroutine.create(f)
		repeat
			local ok, err = coroutine.resume(co, ...)
			if not ok then error(err) end
		until coroutine.status(co) == "dead"
	end

	local function linesOf(item)
		local lines = { }
		for _, key in ipairs({ "enchantModLines", "implicitModLines", "explicitModLines" }) do
			for _, l in ipairs(item[key] or { }) do lines[#lines + 1] = l.line end
		end
		return table.concat(lines, ". ")
	end

	-- Items: every item of the build, the shared ones, and the program's own lists with their filters
	-- and what they are sorted by.
	local lists = { { "uniqueDB", "Uniques: search, filter and sort" }, { "rareDB", "Rare templates: search and filter" }, { "visceraDB", "Viscera: search and filter" } }
	function extra.items(build)
		local tab = build.itemsTab
		local function edit(item)
			local copy = new("Item"):Item(item.raw)
			copy:NormaliseQuality()
			tab:SetDisplayItem(copy)
		end
		node(2, "allitems", "menu", "All items of this build")
		for _, id in ipairs(tab.itemOrderList) do
			local it = tab.items[id]
			local name = strip(it.name)
			node(3, "it:" .. id, "menu", name)
			node(4, "it:" .. id .. ":is", "info", linesOf(it), "")
			button(4, "it:" .. id .. ":edit", "Change " .. name, "In Path of Building's item editor.", function()
				local copy = new("Item"):Item(it:BuildRaw())
				copy.id = it.id
				tab:SetDisplayItem(copy)
			end)
			button(4, "it:" .. id .. ":copy", "Copy " .. name .. " as text", "", function() Copy(it:BuildRaw()) end)
			button(4, "it:" .. id .. ":delete", "Delete " .. name, "", function() tab:DeleteItem(it) end)
		end
		button(3, "it-unused", "Delete the items that are not used", "", function() tab.controls.itemList.controls.deleteUnused.onClick() end)
		button(3, "it-all", "Delete all items", "It asks first.", function() tab.controls.itemList.controls.deleteAll.onClick() end)
		button(3, "it-sort", "Sort the items", "", function() tab:SortItemList() end)
		if #main.sharedItemList > 0 then
			node(2, "shareditems", "menu", "Items shared by all builds")
			for i, it in ipairs(main.sharedItemList) do button(3, "shared:" .. i, strip(it.name), linesOf(it), function() edit(it) end) end
		end
		for _, l in ipairs(lists) do
			local c = tab.controls[l[1]]
			if c then
				if not c.leaguesAndTypesLoaded and c.LoadLeaguesAndTypes then pcall(c.LoadLeaguesAndTypes, c) end
				local id = "db:" .. l[1]
				node(2, id, "menu", l[2])
				controlsMenu(3, id .. ":", c.controls, function(n) return not tostring(n):find("scroll") end, true)
				node(3, id .. ":list", "more", "Show the list", "", "Move right on an item to open it in the item editor, and add it from there.")
				more[id .. ":list"] = function()
					finish(c.ListBuilder, c)
					local keys = { }
					for k, it in pairs(c.db.list) do keys[it] = k end
					for i = 1, math.min(200, #c.list) do
						local it = c.list[i]
						local by = c.sortDetail and c.sortDetail.stat and it.measuredPower
						node(1, "dbi:" .. l[1] .. ":=" .. tostring(keys[it]), "do", it.name, by and by > -math.huge and string.format("%.4g", by) or "", linesOf(it))
					end
					if #c.list == 0 then node(1, "none", "info", "No items found that match those filters", "") end
				end
			end
		end
		button(2, "tradefor", "Trade for these items", "Path of Building's own window. The searches need its connection to the trade site.", function() tab:UpdateSockets() tab.tradeQuery:PriceItem() end)
	end

	-- Gems: the page's options, and the gems for a group by what they add, as its name box sorts them.
	function extra.gems(build)
		local tab = build.skillsTab
		node(2, "gemoptions", "menu", "Gem options")
		some(3, "opt:", tab.controls, { "sortGemsByDPS", "sortGemsByDPSFieldControl", "defaultLevel", "defaultQuality", "showSupportGemTypes", "showLegacyGems" },
			{ sortGemsByDPSFieldControl = "Sort gems by", defaultLevel = "Default gem level", defaultQuality = "Default gem quality", showSupportGemTypes = "Show support gems" })
	end
	function extra.group(build, gi, grp, id)
		local tab = build.skillsTab
		node(3, id .. ":label", "paste", "Label", grp.label or "", "", nil, function(v) grp.label = strip(v) tab:ProcessSocketGroup(grp) end)
		local best = "gb:" .. gi .. ":"
		node(3, best, "more", "Add a gem, the best for it first", "", "Sorted by what Gem options say.")
		more[best] = function()
			tab:SetDisplayGroup(grp)
			tab:UpdateGemSlots()
			local sel = tab.gemSlots[#grp.gemList + 1].nameSpec
			sel.sortCache, sel.searchStr, sel.list = nil, "", { }
			sel:UpdateSortCache()
			finish(sel.DPSBuilder, sel)
			local ids = { }
			for gem in pairs(sel.gems) do if sel.sortCache.canSupport[gem] or not sel.gems[gem].grantedEffect.support then ids[#ids + 1] = gem end end
			sel:SortGemList(ids)
			local base = sel.sortCache.baseDPS or 0
			for i = 1, math.min(80, #ids) do
				local d = (sel.sortCache.dps[ids[i]] or base) - base
				node(1, "gl:" .. gi .. ":=" .. sel.gems[ids[i]].name, "do", sel.gems[ids[i]].name,
					math.abs(d) < 0.05 and "no change" or (d > 0 and "+" or "minus ") .. (base > 0 and string.format("%.1f%%", math.abs(d) / base * 100) or string.format("%.4g", math.abs(d))))
			end
		end
		button(3, id .. ":sockets", "Optimise Sockets", "The item's sockets are made to fit its gems.", function()
			tab:SetDisplayGroup(grp)
			tab.controls.groupList.selIndex, tab.controls.groupList.selValue = gi, grp
			assert(shown(tab.controls.optimiseSockets) and tab.controls.optimiseSockets:IsEnabled(), "no item with sockets for this group")
			tab.controls.optimiseSockets.onClick()
		end)
	end

	-- The tree: search, tattoos, links, and against another tree of the same build.
	local find = ""
	local function text(n) return table.concat(n.sd or { }, ". ") end
	local function passive(spec, n)
		if n.alloc then node(1, "refund:" .. n.id, "do", n.dn, "taken, give back", text(n))
		elseif n.type == "Mastery" or not n.path then node(1, "seen:" .. n.id, "info", n.dn, n.type == "Mastery" and "mastery" or "no way there", text(n))
		else node(1, "take:" .. n.id, "do", n.dn, n.pathDist .. (n.pathDist == 1 and " point" or " points") .. " away", text(n)) end
	end
	local function against(id, label, spec, other)
		for _, way in ipairs({ { ":theirs", "only in " .. label, other, spec }, { ":yours", "not in " .. label, spec, other } }) do
			local list = { }
			for nid, n in pairs(way[3].allocNodes) do
				if not way[4].allocNodes[nid] and n.dn and n.type ~= "ClassStart" and n.type ~= "AscendClassStart" then list[#list + 1] = n end
			end
			table.sort(list, function(a, b) if (a.type == "Normal") ~= (b.type == "Normal") then return b.type == "Normal" end if a.dn ~= b.dn then return a.dn < b.dn end return a.id < b.id end)
			node(3, id .. way[1], "more", "Passives " .. way[2], tostring(#list))
			more[id .. way[1]] = function()
				for _, n in ipairs(list) do passive(spec, spec.nodes[n.id] or n) end
				if #list == 0 then node(1, "none", "info", "None", "") end
			end
		end
	end
	function extra.tree(build)
		local spec, tab = build.spec, build.treeTab
		node(2, "treefind", "paste", "Search the tree, for the clipboard's text", find, "A name, or words of what a passive does.", nil, function(v) find = strip(v) end)
		if find ~= "" then
			node(2, "treefound", "more", "Passives with " .. find, "")
			more["treefound"] = function()
				local list, want = { }, find:lower()
				for _, n in pairs(spec.nodes) do if n.dn and (n.dn:lower():find(want, 1, true) or text(n):lower():find(want, 1, true)) then list[#list + 1] = n end end
				table.sort(list, function(a, b) local x, y = a.alloc and 0 or a.pathDist or 9999, b.alloc and 0 or b.pathDist or 9999 if x ~= y then return x < y end return a.id < b.id end)
				for _, n in ipairs(list) do passive(spec, n) end
				if #list == 0 then node(1, "none", "info", "None", "") end
			end
		end
		node(2, "tattoos", "more", "Change a passive with a tattoo", "", "The passives you have that one can change. Path of Building's own window comes up.")
		more["tattoos"] = function()
			local list = { }
			for _, n in pairs(spec.allocNodes) do
				if (n.isAttribute or n.type == "Notable" or n.type == "Keystone" or n.type == "Mastery" or spec.hashOverrides[n.id] or n.dn == "Strength" or n.dn == "Dexterity" or n.dn == "Intelligence")
				   and not n.ascendancyName and spec.tree.nodes[n.id] then list[#list + 1] = n end
			end
			table.sort(list, function(a, b) if a.dn ~= b.dn then return a.dn < b.dn end return a.id < b.id end)
			for _, n in ipairs(list) do node(1, "tattoo:" .. n.id, "do", n.dn, spec.hashOverrides[n.id] and "changed" or "", text(n)) end
			if #list == 0 then node(1, "none", "info", "None", "") end
		end
		button(2, "resetwindow", "Remove all tattoos, or reset the tree", "Path of Building's own window.", function() tab.controls.reset.onClick() end)
		button(2, "treeimport", "Import a tree link", "Path of Building's own window.", function() tab:OpenImportPopup() end)
		button(2, "treeexport", "Export the tree as a link", "Path of Building's own window.", function() tab:OpenExportPopup() end)
		if shown(tab.controls.specConvert) then
			button(2, "convertone", "Convert to the latest tree version", "", function() tab.controls.specConvert.onClick() end)
			button(2, "convertall", "Convert all trees to the latest version", "", function() tab.controls.specConvertAll.onClick() end)
		end
		for i, other in ipairs(tab.specList) do
			if i ~= tab.activeSpec then
				local label = other.title or "Default"
				node(2, "vs:" .. i, "menu", "Compare with the tree " .. label)
				against("vs:" .. i, label, spec, other)
			end
		end
	end

	function extra.party(build)
		some(2, "party/", build.partyTab.controls, { "importCodeDestination", "appendNotReplace", "ShowAdvanceTools", "clear", "removeEffects", "rebuild" }, { importCodeDestination = "What is taken from a build code" })
	end

	function extra.notes(build)
		local c = build.notesTab.controls.edit
		node(1, "m-notes", "menu", "Notes")
		local n = 0
		for l in (c.buf or ""):gmatch("[^\n]+") do if strip(l) ~= "" then n = n + 1 node(2, "note" .. n, "info", l, "") end end
		if n == 0 then node(2, "note0", "info", "No notes", "") end
		button(2, "notes:copy", "Copy the notes", "", function() Copy(c.buf) end)
		node(2, "notes:add", "paste", "Add the clipboard's text to the notes", "", "", nil, function(v) c:SetText((c.buf ~= "" and c.buf .. "\n" or "") .. v:gsub("\\n", "\n"), true) end)
		node(2, "notes:set", "paste", "Replace the notes with the clipboard's text", "", "", nil, function(v) c:SetText((v:gsub("\\n", "\n")), true) end)
	end

	function extra.share(build)
		local tab = build.importTab
		node(1, "m-share", "menu", "Import, export and general settings")
		some(2, "share:", tab.controls, { "enablePartyExportBuffs" })
		button(2, "share:code", "Copy this build as a build code", "", function()
			tab.controls.generateCode.onClick()
			tab.controls.generateCodeCopy.onClick()
		end)
		node(2, "share:in", "paste", "Replace this build with a build code from the clipboard", "", "", nil, function(v)
			tab.controls.importCodeIn:SetText(v, true)
			assert(tab.importCodeXML, "that is not a build code")
			local xml = tab.importCodeXML
			build:Shutdown()
			build:Init(false, "Imported build", xml)
		end)
		button(2, "options", "General settings of Path of Building", "Its own window. They last until it is closed: the mod changes nothing of the installed program.", function() main:OpenOptionsPopup() end)
	end

	-- The Compare page: another build beside this one.
	local function stat(ds, v) return (string.format("%" .. (ds.fmt or ".1f"), v * ((ds.pc or ds.mod) and 100 or 1) - (ds.mod and 100 or 0))) end
	local function configValue(tab, def, v) return strip(tab:FormatConfigValue(def, v)) end
	function extra.compare(build)
		local ct = build.compareTab
		node(1, "m-compare", "menu", "Compare with another build")
		node(2, "cmp:code", "paste", "Add a build code from the clipboard", "", "", nil, function(v)
			local ok, good = pcall(ct.ImportFromCode, ct, (v:gsub("%s", "")))
			assert(ok and good, "that is not a build code")
		end)
		local followed = PobRead(POBCALC_DIR .. "/../build-code.txt")
		if followed and followed:find("%S") then
			button(2, "cmp:followed", "Add the build you follow", "", function() assert(ct:ImportFromCode((followed:gsub("%s", ""))), "it could not be read") ct:GetActiveCompare().label = "The build you follow" ct:UpdateBuildSelector() end)
		end
		local e = ct:GetActiveCompare()
		if not e then return end
		if e.buildFlag then e:Rebuild() end
		local builds = { }
		for i, x in ipairs(ct.compareEntries) do builds[i] = { i, x.label or "Build " .. i } end
		node(2, "cmp:which", "list", "Compared with", ct.activeCompareIndex, "", builds, function(v) ct.activeCompareIndex = num(v) ct:UpdateBuildSelector() end)
		ct:UpdateSetSelectors(e)
		for _, d in ipairs({ { "compareSpecSelect", "Its passive tree" }, { "compareSkillSetSelect", "Its skill set" }, { "compareItemSetSelect", "Its item set" }, { "compareConfigSetSelect", "Its configuration set" },
		                     { "cmpSocketGroup", "Its skill group" }, { "cmpMainSkill", "Its main skill" }, { "cmpSkillPart", "Its skill part" }, { "cmpMinion", "Its minion" }, { "cmpMinionSkill", "Its minion skill" } }) do
			local c = ct.controls[d[1]]
			if c and c.shown ~= false and #c.list > 1 then dropDown(2, "cmp:" .. d[1], d[2], { shown = true, list = c.list, selIndex = c.selIndex, selFunc = function(i, v) c.selIndex = i c.selFunc(i, v) end }) end
		end
		for _, d in ipairs({ { "cmpStageCount", "Its stages" }, { "cmpMineCount", "Its active mines" } }) do
			local c = ct.controls[d[1]]
			if c and c.shown == true then node(2, "cmp:" .. d[1], "number", d[2], c.buf, "", nil, function(v) c:SetText(v, true) end) end
		end
		-- Yours first in every line, then the other's.
		local mine, theirs = build.calcsTab.mainOutput, e:GetOutput()
		node(2, "cmp-sum", "menu", "The numbers, yours and the other's")
		local seen = { }
		for i, ds in ipairs(build.displayStats) do
			local a, b = ds.stat and mine[ds.stat], ds.stat and theirs[ds.stat]
			if ds.childStat then a, b = type(a) == "table" and a[ds.childStat], type(b) == "table" and b[ds.childStat] end
			a, b = tonumber(a) or 0, tonumber(b) or 0
			if ds.label and not ds.hideStat and not seen[ds.stat .. (ds.childStat or "")] and (a ~= 0 or b ~= 0) then
				seen[ds.stat .. (ds.childStat or "")] = true
				local ok, x, y = pcall(function() return stat(ds, a), stat(ds, b) end)
				if ok then node(3, "cmpstat" .. i, "info", ds.label, x == y and x .. ", the same" or x .. ", the other " .. y) end
			end
		end
		node(2, "cmp-tree", "menu", "Passives")
		against("cmptree", "the other", build.spec, e.spec)
		button(3, "cmp:copytree", "Copy the other's tree to yours, not in use", "", function() ct:CopyCompareSpecToPrimary(false) end)
		button(3, "cmp:usetree", "Use the other's tree", "", function() ct:CopyCompareSpecToPrimary(true) end)
		node(2, "cmp-items", "menu", "Items")
		for _, slot in ipairs(build.itemsTab.orderedSlots) do
			local name = slot.slotName
			local other = e.itemsTab.slots[name]
			local a, b = build.itemsTab.items[slot.selItemId], other and e.itemsTab.items[other.selItemId]
			if a or b then
				local id, label = "cmpit:" .. name, slot.label or name
				node(3, id, "menu", label, (a and strip(a.name) or "none") .. ", the other " .. (b and strip(b.name) or "none"))
				if a then node(4, id .. ":a", "info", "Yours", linesOf(a)) end
				if b then
					node(4, id .. ":b", "info", "The other's", linesOf(b))
					button(4, id .. ":use", "Use the other's " .. label, "", function() ct:CopyCompareItemToPrimary(name, e, true) end)
					button(4, id .. ":copy", "Add the other's " .. label .. " to your items", "", function() ct:CopyCompareItemToPrimary(name, e, false) end)
				end
			end
		end
		node(2, "cmp-skills", "menu", "Skills")
		for _, side in ipairs({ { "Yours", build, "a" }, { "The other's", e, "b" } }) do
			for i, grp in ipairs(side[2].skillsTab.socketGroupList) do
				local gems = { }
				for _, g in ipairs(grp.gemList or { }) do gems[#gems + 1] = strip(g.grantedEffect and g.grantedEffect.name or g.nameSpec) .. " " .. (g.level or 1) end
				if #gems > 0 then node(3, "cmpsk" .. side[3] .. i, "info", side[1], table.concat(gems, ", ") .. (grp.enabled and "" or ", not in use")) end
			end
		end
		node(2, "cmp-config", "menu", "Configuration that differs")
		local pin, cin, some = build.configTab.input, e.configTab.input, false
		for _, def in ipairs(ct.configOptions) do
			if def.var and def.label and def.type ~= "text" then
				local a, b = ct:NormalizeConfigVals(def, pin[def.var], cin[def.var])
				if a ~= b then some = true node(3, "cmpcfg:" .. def.var, "info", def.label, configValue(ct, def, a) .. ", the other " .. configValue(ct, def, b)) end
			end
		end
		if not some then node(3, "cmpcfg0", "info", "Nothing", "") end
		button(3, "cmp:copyconfig", "Copy the other's configuration to yours", "", function() ct:CopyCompareConfig() end)
		-- The Calcs page of both, only the lines that differ, as the program shows them at first.
		node(2, "cmp:calcs", "more", "Calculations that differ", "")
		more["cmp:calcs"] = function()
			local mineEnv, otherEnv, n = build.calcsTab.calcsEnv, e.calcsTab.calcsEnv or e.calcsTab.mainEnv, 0
			for _, section in ipairs(build.calcsTab.sectionList) do
				if not section.hasControls then
					for subi, sub in ipairs(section.subSection) do
						for _, row in ipairs(sub.data) do
							if row.label then
								local vals = { { }, { } }
								for s, side in ipairs({ { build.calcsTab, mineEnv }, { e.calcsTab, otherEnv } }) do
									if select(2, pcall(side[1].CheckFlag, side[1], row)) == true then
										for _, col in ipairs(row) do
											local ok, t = pcall(function() return col.format and side[1]:CheckFlag(col) and formatCalcStr(col.format, side[2].player, col) or "" end)
											t = ok and strip(t) or ""
											if t ~= "" then table.insert(vals[s], t) end
										end
									end
								end
								local a, b = table.concat(vals[1], ", "), table.concat(vals[2], ", ")
								if a ~= b then n = n + 1 node(1, "cmpc" .. n, "info", strip(section.subSection[1].label) .. ", " .. strip(row.label), (a ~= "" and a or "none") .. ", the other " .. (b ~= "" and b or "none")) end
							end
						end
					end
				end
			end
			if n == 0 then node(1, "cmpc0", "info", "Nothing", "") end
		end
		node(2, "cmp-power", "menu", "What of the other's would help you most")
		for _, c in ipairs({ { "treeNodes", "Count passives" }, { "items", "Count items" }, { "skillGems", "Count skills" }, { "supportGems", "Count supports" }, { "config", "Count configuration" } }) do
			node(3, "cmp:cat:" .. c[1], "check", c[2], ct.comparePowerCategories[c[1]] and 1 or 0, "", nil, function(v) ct.comparePowerCategories[c[1]] = yes(v) end)
		end
		for _, st in ipairs(data.powerStatList) do
			if st.stat and not st.ignoreForNodes then
				local id = "power:cmp:" .. st.stat
				node(3, id, "more", st.label, "")
				more[id] = function()
					finish(ct.ComparePowerBuilder, ct, e, st, ct.comparePowerCategories)
					local list = ct.comparePowerResults or { }
					table.sort(list, function(a, b) return (a.impact or 0) > (b.impact or 0) end)
					for i = 1, math.min(60, #list) do
						local r = list[i]
						node(1, "cmpp" .. i, "info", r.category .. ": " .. strip(r.name), strip(r.combinedImpactStr or r.impactStr) .. (r.perPointStr and ", " .. strip(r.perPointStr) .. " a point, " .. tostring(r.pathDist) .. " points" or ""))
					end
					if #list == 0 then node(1, "cmpp0", "info", "Nothing", "") end
				end
			end
		end
		button(2, "cmp:remove", "Stop comparing with this build", "", function() ct:RemoveBuild(ct.activeCompareIndex) end)
	end

	-- One search over every page, for the program's search boxes.
	local pageFind = ""
	function extra.find()
		node(1, "m-find", "menu", "Search all these pages")
		node(2, "pagefind", "paste", "Search for the clipboard's text", pageFind, "A word of an option's or a number's name.", nil, function(v) pageFind = strip(v) end)
		if pageFind == "" then return end
		node(2, "pagefound", "more", "Lines with " .. pageFind, "")
		more["pagefound"] = function()
			local want, n = pageFind:lower(), 0
			local all = extra.written
			for _, l in ipairs(all) do
				if l[3] ~= "menu" and l[2] ~= "pagefind" and l[2] ~= "pagefound" and strip(l[4]):lower():find(want, 1, true) then
					n = n + 1
					node(1, l[2], l[3], l[4], l[5], l[6], l[7])
				end
			end
			if n == 0 then node(1, "none", "info", "None", "") end
		end
	end

	function extra.resolve(build, id)
		local db, name = id:match("^dbi:(%w+):=(.+)$")
		if db then return function()
			local item = assert(main[db].list[name], "no such item")
			local copy = new("Item"):Item(item.raw)
			copy:NormaliseQuality()
			build.itemsTab:SetDisplayItem(copy)
		end end
		local nid = id:match("^tattoo:(%d+)$")
		if nid then return function() build.treeTab:ModifyNodePopup(assert(build.spec.nodes[num(nid)], "no such passive")) end end
	end
end

-- Long lists to pick from: letters first, then the names under each.
local function letters(build, prefix, names)
	local seen = { }
	for _, n in ipairs(names) do
		local l = n:sub(1, 1):upper()
		if not seen[l] then seen[l] = { } end
		table.insert(seen[l], n)
	end
	local order = { }
	for l in pairs(seen) do order[#order + 1] = l end
	table.sort(order)
	for _, l in ipairs(order) do
		node(1, prefix .. l, "more", l, #seen[l] .. (#seen[l] == 1 and " name" or " names"))
		more[prefix .. l] = function()
			table.sort(seen[l])
			for _, n in ipairs(seen[l]) do node(1, prefix .. "=" .. n, "do", n, "") end
		end
	end
end

local function gemNames(want)
	local names, seen = { }, { }
	for _, g in pairs(data.gems) do
		if want(g) and not seen[g.name] then seen[g.name] = true names[#names + 1] = g.name end
	end
	return names
end

local function addGem(build, grp, name)
	table.insert(grp.gemList, { nameSpec = name, level = 20, quality = 0, enabled = true, enableGlobal1 = true, enableGlobal2 = true, count = 1, new = true })
	build.skillsTab:ProcessSocketGroup(grp)
	local gem = grp.gemList[#grp.gemList]
	if not gem.gemData then
		table.remove(grp.gemList)
		build.skillsTab:ProcessSocketGroup(grp)
		error("no gem of that name")
	end
	-- As Gem options say, like a gem picked in the program.
	gem.level = build.skillsTab:ProcessGemLevel(gem.gemData) or gem.level
	gem.quality = tonumber(build.skillsTab.defaultGemQuality) or 0
	build.skillsTab:ProcessSocketGroup(grp)
end

local function takeNode(build, id, effect)
	local spec = build.spec
	local n = assert(spec.nodes[id], "no such passive")
	assert(n.path or n.alloc, "no way to that passive")
	if effect then
		for k, e in pairs(spec.masterySelections) do assert(e ~= effect or k == id, "you have that bonus at another mastery") end
		spec.masterySelections[id] = effect
	end
	if not n.alloc then spec:AllocNode(n) else spec:BuildAllDependsAndPaths() end
	spec:AddUndoState()
end

-- What was picked in a list that is no longer the page's: found by its name.
local function resolve(build, id)
	local own = extra.resolve(build, id)
	if own then return own end
	local node, effect = id:match("^take:(%d+):?(%d*)$")
	if node then return function() takeNode(build, num(node), num(effect)) end end
	node = id:match("^refund:(%d+)$")
	if node then return function()
		local n = build.spec.nodes[num(node)]
		assert(n and n.alloc, "that passive is not taken")
		build.spec:DeallocNode(n)
		build.spec:AddUndoState()
	end end
	local slot, name = id:match("^uq:(.-):=(.+)$")
	if slot then return function()
		local item = assert(__mainObject__.main.uniqueDB.list[name], "no such unique")
		item = new("Item"):Item(item.raw)
		item:NormaliseQuality()
		build.itemsTab:AddItem(item, true)
		build.itemsTab:PopulateSlots()
		build.itemsTab.slots[slot]:SetSelItemId(item.id)
	end end
	local group
	group, name = id:match("^gl:(%d+):=(.+)$")
	if group then return function() addGem(build, assert(build.skillsTab.socketGroupList[num(group)], "no such group"), name) end end
	name = id:match("^ng:=(.+)$")
	if name then return function()
		local grp = { label = "", enabled = true, gemList = { } }
		table.insert(build.skillsTab.socketGroupList, grp)
		addGem(build, grp, name)
	end end
end

local function treeMenu(build)
	local spec, tab = build.spec, build.treeTab
	node(1, "m-passives", "menu", "Passives")
	local used, asc = spec:CountAllocNodes()
	node(2, "points", "info", "Points used", tostring(used) .. ", ascendancy " .. tostring(asc or 0))
	local function text(n) return table.concat(n.sd or { }, ". ") end
	local function nodes(want)
		local list = { }
		for _, n in pairs(spec.nodes) do if n.dn and want(n) then list[#list + 1] = n end end
		return list
	end
	local function near(id, label, want)
		node(2, id, "more", label, "")
		more[id] = function()
			local list = nodes(function(n) return not n.alloc and n.path and n.pathDist and n.pathDist < 1000 and want(n) end)
			table.sort(list, function(a, b) if a.pathDist ~= b.pathDist then return a.pathDist < b.pathDist end return a.dn < b.dn end)
			for i, n in ipairs(list) do
				local far = n.pathDist .. (n.pathDist == 1 and " point" or " points")
				if n.type == "Mastery" then
					for _, m in ipairs(n.masteryEffects or { }) do
						local e = spec.tree.masteryEffects[m.effect]
						if e then node(1, "take:" .. n.id .. ":" .. m.effect, "do", n.dn .. ": " .. table.concat(e.sd or e.stats or { }, ", "), far) end
					end
				else node(1, "take:" .. n.id, "do", n.dn, far, text(n)) end
			end
			if #list == 0 then node(1, "none", "info", "None", "") end
		end
	end
	near("near:notable", "Take a notable, nearest first", function(n) return n.type == "Notable" and not n.ascendancyName end)
	near("near:keystone", "Take a keystone, nearest first", function(n) return n.type == "Keystone" end)
	near("near:next", "Take a passive next to yours", function(n) return n.pathDist == 1 and n.type ~= "Mastery" and not n.ascendancyName end)
	near("near:mastery", "Take a mastery bonus, nearest first", function(n) return n.type == "Mastery" end)
	near("near:socket", "Take a jewel socket, nearest first", function(n) return n.type == "Socket" end)
	near("near:ascendancy", "Take an ascendancy passive", function(n) return n.ascendancyName ~= nil end)
	node(2, "refunds", "more", "Give back a passive", "", "Those that hang on it go too.")
	more["refunds"] = function()
		local list = nodes(function(n) return n.alloc and n.type ~= "ClassStart" and n.type ~= "AscendClassStart" end)
		table.sort(list, function(a, b) if a.dn ~= b.dn then return a.dn < b.dn end return a.id < b.id end)
		for _, n in ipairs(list) do
			local go = #(n.depends or { })
			node(1, "refund:" .. n.id, "do", n.dn, go > 1 and go .. " points" or "1 point", text(n))
		end
		if #list == 0 then node(1, "none", "info", "None", "") end
	end
	button(2, "resettree", "Reset the tree", "Every passive is given back.", function() spec:ResetNodes() spec:BuildAllDependsAndPaths() spec:AddUndoState() end)
	button(2, "jewelfinder", "Find a timeless jewel", "Path of Building's own window.", function() tab:FindTimelessJewel() end)
	button(2, "managetrees", "Manage trees", "", function() tab:OpenSpecManagePopup() end)
	extra.tree(build)
	if shown(tab.controls.versionSelect) then dropDown(2, "treeversion", "Tree version", tab.controls.versionSelect) end
end

local configList
local function configMenu(build)
	local tab = build.configTab
	configList = configList or require("Modules.ConfigOptions")
	tab.toggleConfigs = showAll
	node(1, "m-config", "menu", "Configuration")
	node(2, "showall", "check", "Show all configurations, also those that do not matter for this character", showAll and 1 or 0, "", nil, function(v) showAll = yes(v) end)
	local head, written
	for _, o in ipairs(configList) do
		if o.section then head, written = o.section, false
		elseif o.var and o.type and o.type ~= "text" and tab.varControls[o.var] and shown(tab.varControls[o.var]) then
			if not written then node(2, "s-" .. head, "menu", head) written = true end
			local tip = tipOf(tab.varControls[o.var])
			local v, id = tab.input[o.var], "cfg:" .. o.var
			local function set(x) tab.input[o.var] = x tab:BuildModList() tab:UpdateControls() end
			if o.type == "check" then
				node(3, id, "check", o.label, v and 1 or 0, tip, nil, function(x) set(yes(x)) end)
			elseif o.type == "list" then
				local list, now = { }, nil
				for i, e in ipairs(o.list) do
					local label = strip(e.label)
					-- A map modifier is drawn as its effect with its name behind.
					local tail = type(e.val) == "string" and #label > #e.val and label:sub(-#e.val) == e.val
					list[i] = { tostring(e.val), tail and e.val .. ", " .. label:sub(1, -#e.val - 1) or label }
					if e.val == v then now = tostring(e.val) end
				end
				node(3, id, "list", o.label, now or list[1][1], tip, list, function(x)
					for _, e in ipairs(o.list) do if tostring(e.val) == x then set(e.val) end end
				end)
			else
				local other = tab.placeholder[o.var]
				node(3, id, o.type == "integer" and "integer" or "number", o.label, v or (other and "by itself " .. other) or "", tip, nil, function(x) set(num(x)) end)
			end
		end
	end
	node(2, "s-Custom Modifiers", "menu", "Custom Modifiers")
	local blocks = tab.configSets[tab.activeConfigSetId].customModsList or { }
	button(3, "newmods", "Add a group of custom modifiers", "", function() table.insert(blocks, { title = "Group " .. #blocks + 1, enabled = true, text = "" }) end)
	for i, block in ipairs(blocks) do
		if #blocks > 1 then button(3, "delmods:" .. i, "Delete the group " .. (block.title or i), "", function() table.remove(blocks, i) tab:BuildModList() end) end
		node(3, "modon:" .. i, "check", "Custom modifiers " .. (block.title or i) .. ", in use", block.enabled ~= false and 1 or 0, block.text or "", nil, function(v) block.enabled = yes(v) tab:BuildModList() end)
		node(3, "mods:" .. i, "paste", "Custom modifiers " .. (block.title or i), block.text or "", "One modifier on each line, as an item says it.", nil, function(v)
			block.text = v:gsub("\\n", "\n") tab:BuildModList() tab:UpdateControls()
		end)
	end
end

local function gemsMenu(build)
	local tab = build.skillsTab
	node(1, "m-gems", "menu", "Skills and gems")
	local seen = { }
	node(2, "ng:", "more", "Add a skill, by letter", "")
	more["ng:"] = function() letters(build, "ng:", gemNames(function(g) return g.grantedEffect and not g.grantedEffect.support end)) end
	button(2, "managesets", "Manage skill sets", "", function() tab.controls.setManage.onClick() end)
	extra.gems(build)
	for gi, grp in ipairs(tab.socketGroupList) do
		if not grp.source then
			local name = strip(grp.displayLabel or grp.label or "")
			local where = grp.slot or "none"
			seen[where] = (seen[where] or 0) + 1
			local id = "g:" .. where .. seen[where]
			local function touch() tab:ProcessSocketGroup(grp) end
			node(2, id, "menu", name ~= "" and name or "Group " .. gi, grp.slot or "")
			node(3, id .. ":on", "check", "Group in use", grp.enabled and 1 or 0, "", nil, function(v) grp.enabled = yes(v) touch() end)
			node(3, fullId(gi, grp) .. "@", "check", "Include in Full DPS", grp.includeInFullDPS and 1 or 0, "Its damage is added to the damage of all your skills together.", nil, function(v) grp.includeInFullDPS = yes(v) touch() end)
			if grp.includeInFullDPS then node(3, id .. ":count", "number", "Count", grp.groupCount or 1, "", nil, function(v) grp.groupCount = num(v) or 1 touch() end) end
			for i, g in ipairs(grp.gemList) do
				local gid = id .. ":" .. i
				local gname = g.nameSpec or "?"
				node(3, gid, "menu", gname, "level " .. (g.level or 1) .. ", quality " .. (g.quality or 0))
				node(4, gid .. ":on", "check", gname .. ", in use", g.enabled and 1 or 0, "", nil, function(v) g.enabled = yes(v) touch() end)
				node(4, gid .. ":level", "number", gname .. ", level", g.level or 1, "", nil, function(v) g.level = num(v) or 1 touch() end)
				node(4, gid .. ":quality", "number", gname .. ", quality", g.quality or 0, "", nil, function(v) g.quality = num(v) or 0 touch() end)
				node(4, gid .. ":count", "number", gname .. ", count", g.count or 1, "", nil, function(v) g.count = num(v) or 1 touch() end)
				button(4, gid .. ":delete", "Remove " .. gname, "", function() table.remove(grp.gemList, i) touch() end)
				if g.gemData and g.gemData.secondaryGrantedEffect then
					node(4, gid .. ":g1", "check", strip(g.gemData.grantedEffect.name) .. ", its effect in use", g.enableGlobal1 and 1 or 0, "", nil, function(v) g.enableGlobal1 = yes(v) touch() end)
					node(4, gid .. ":g2", "check", strip(g.gemData.secondaryGrantedEffect.name) .. ", its effect in use", g.enableGlobal2 and 1 or 0, "", nil, function(v) g.enableGlobal2 = yes(v) touch() end)
				end
			end
			local places, place = { { "", "None" } }, grp.slot or ""
			for _, slot in ipairs(build.itemsTab.orderedSlots) do
				if not slot.nodeId and not slot.slotName:find("Flask") and not slot.slotName:find("Abyssal") then places[#places + 1] = { slot.slotName, slot.slotName } end
			end
			node(3, id .. ":slot", "list", "Socketed in", place, "", places, function(v) grp.slot = v ~= "" and v or nil touch() end)
			if grp.slot then
				local imbued = { { "", "None" } }
				for _, n in ipairs(gemNames(function(g) return g.grantedEffect and g.grantedEffect.support end)) do imbued[#imbued + 1] = { n, n } end
				table.sort(imbued, function(a, b) return a[1] < b[1] end)
				node(3, id .. ":imbued", "list", "Imbued Support", grp.imbuedSupport or "", "", imbued, function(v)
					if v == "" then grp.imbuedSupport, tab.imbuedSupportBySlot[grp.slot] = nil, nil
					else
						local gem = assert(tab:FindImbuedSupport(v), "that support cannot be imbued")
						grp.imbuedSupport, tab.imbuedSupportBySlot[grp.slot] = gem.name, gem.grantedEffect
					end
					touch()
				end)
			end
			node(3, "gl:" .. gi .. ":", "more", "Add a gem, by letter", "")
			more["gl:" .. gi .. ":"] = function() letters(build, "gl:" .. gi .. ":", gemNames(function(g) return true end)) end
			extra.group(build, gi, grp, id)
			button(3, id .. ":delete", "Delete this group", "", function() table.remove(tab.socketGroupList, gi) build.mainSocketGroup = 1 end)
			node(3, id .. ":add", "paste", "Add a gem by its name, from the clipboard", "", "Copy the gem's name first.", nil, function(v)
				addGem(build, grp, strip(v))
			end)
		end
	end
end

local function itemsMenu(build)
	local tab = build.itemsTab
	node(1, "m-items", "menu", "Items and flasks")
	node(2, "swap", "check", "Use the second weapon set", tab.activeItemSet.useSecondWeaponSet and 1 or 0, "", nil, function(v)
		tab.activeItemSet.useSecondWeaponSet = yes(v)
	end)
	for _, slot in ipairs(tab.orderedSlots) do
		if shown(slot) and not slot.inactive and (not slot.nodeId or build.spec.allocNodes[slot.nodeId]) then
			local item = tab.items[slot.selItemId]
			local list = { { 0, "None" } }
			for _, id in ipairs(tab.itemOrderList) do
				local it = tab.items[id]
				if it and tab:IsItemValidForSlot(it, slot.slotName) then list[#list + 1] = { id, it.name } end
			end
			local lines = { }
			if item then
				for _, key in ipairs({ "enchantModLines", "implicitModLines", "explicitModLines" }) do
					for _, l in ipairs(item[key] or { }) do lines[#lines + 1] = l.line end
				end
			end
			if item or #list > 1 then
				if slot.controls.activate and item then
					node(2, "flask:" .. slot.slotName, "check", (slot.label or slot.slotName) .. " in use, " .. strip(item.name), slot.active and 1 or 0, table.concat(lines, ". "), nil, function(v)
						slot.active = yes(v)
						slot.controls.activate.state = slot.active
						tab.activeItemSet[slot.slotName].active = slot.active
					end)
				end
				node(2, "item:" .. slot.slotName, "list", slot.label or slot.slotName, slot.selItemId, table.concat(lines, ". "), list, function(v)
					slot:SetSelItemId(num(v))
				end)
			end
			if item then
				button(2, "edititem:" .. slot.slotName, "Change " .. (slot.label or slot.slotName) .. ": " .. strip(item.name), "Quality, influence, modifiers, enchantment, corruption and the rest, in Path of Building's item editor.", function()
					local copy = new("Item"):Item(item:BuildRaw())
					copy.id = item.id
					tab:SetDisplayItem(copy)
				end)
			end
			local uq = "uq:" .. slot.slotName .. ":"
			node(2, uq, "more", "Unique for " .. (slot.label or slot.slotName) .. ", by letter", "")
			more[uq] = function()
				local names = { }
				for n, it in pairs(__mainObject__.main.uniqueDB.list) do if tab:IsItemValidForSlot(it, slot.slotName) then names[#names + 1] = n end end
				letters(build, uq, names)
			end
		end
	end
	button(2, "craftitem", "Craft an item", "Path of Building's own window: rarity, type and base, then its modifiers.", function() tab.controls.craftDisplayItem.onClick() end)
	extra.items(build)
	button(2, "manageitemsets", "Manage item sets", "", function() tab.controls.setManage.onClick() end)
	node(2, "additem", "paste", "Add an item from the clipboard", "", "Copy an item in the game or on a web page first. It is then in the list of each slot it fits.", nil, function(v)
		local item = new("Item"):Item((v:gsub("\\n", "\n")))
		assert(item.base, "that is not an item")
		tab:AddItem(item, true)
		tab:PopulateSlots()
	end)
end

local function setsMenu(build)
	node(1, "m-tree", "menu", "Level, tree and sets")
	node(2, "level", "number", "Character level", build.characterLevel, "", nil, function(v) build.controls.characterLevel:SetText(v, true) end)
	node(2, "autolevel", "check", "Level worked out from the points spent", build.characterLevelAutoMode and 1 or 0, "", nil, function(v) build.characterLevelAutoMode = yes(v) build.configTab:BuildModList() end)
	dropDown(2, "class", "Class", build.controls.classDrop)
	dropDown(2, "bloodline", "Second ascendancy", build.controls.secondaryAscendDrop)
	button(2, "spectres", "Spectre library", "Path of Building's own window.", function() build:OpenSpectreLibrary() end)
	button(2, "manageconfigs", "Manage configuration sets", "", function() build.configTab.controls.setManage.onClick() end)
	local cls = build.spec.curClass
	if cls and cls.classes then
		local list = { { 0, "None" } }
		for id = 1, 20 do if cls.classes[id] then list[#list + 1] = { id, cls.classes[id].name } end end
		node(2, "ascendancy", "list", "Ascendancy", build.spec.curAscendClassId or 0, "", list, function(v) build.spec:SelectAscendClass(num(v)) build.spec:AddUndoState() end)
	end
	if #build.treeTab.specList > 1 then
		local list = { }
		for i, sp in ipairs(build.treeTab.specList) do list[i] = { i, sp.title or "Default" } end
		node(2, "spec", "list", "Passive tree", build.treeTab.activeSpec, "", list, function(v) build.treeTab:SetActiveSpec(num(v)) end)
	end
	-- The program's loadouts: a tree, a skill set, an item set and a configuration of the same name.
	local titles = { }
	for i, sp in ipairs(build.treeTab.specList) do
		if sp.title and sameTitle(build.skillsTab.skillSets, build.skillsTab.skillSetOrderList, sp.title) then titles[#titles + 1] = { i, sp.title } end
	end
	if #titles > 1 then
		node(2, "loadout", "list", "Loadout: tree, skills, items and configuration together", build.treeTab.activeSpec, "", titles, function(v)
			local title = build.treeTab.specList[num(v)].title
			build.treeTab:SetActiveSpec(num(v))
			for _, x in ipairs({ { build.skillsTab, "skillSets", "skillSetOrderList", "SetActiveSkillSet" }, { build.itemsTab, "itemSets", "itemSetOrderList", "SetActiveItemSet" }, { build.configTab, "configSets", "configSetOrderList", "SetActiveConfigSet" } }) do
				local id = sameTitle(x[1][x[2]], x[1][x[3]], title)
				if id then x[1][x[4]](x[1], id) end
			end
		end)
	end
	local function sets(id, label, tab, all, order, active, set)
		if #tab[order] < 2 then return end
		local list = { }
		for i, k in ipairs(tab[order]) do list[i] = { k, tab[all][k].title or "Default" } end
		node(2, id, "list", label, tab[active], "", list, function(v) tab[set](tab, num(v)) end)
	end
	sets("skillset", "Skill set", build.skillsTab, "skillSets", "skillSetOrderList", "activeSkillSetId", "SetActiveSkillSet")
	sets("itemset", "Item set", build.itemsTab, "itemSets", "itemSetOrderList", "activeItemSetId", "SetActiveItemSet")
	sets("configset", "Configuration set", build.configTab, "configSets", "configSetOrderList", "activeConfigSetId", "SetActiveConfigSet")
end

local buffModes = { { "UNBUFFED", "Unbuffed: as in town" }, { "BUFFED", "Buffed: your auras and buffs" }, { "COMBAT", "In Combat: charges and combat buffs too" }, { "EFFECTIVE", "Effective DPS: curses and the enemy too" } }

-- What a number of the Calcs page is made of, as clicking it there shows.
local function breakdown(build, row)
	local tab, n = build.calcsTab, 0
	local function line(label, value) n = n + 1 node(1, "b" .. n, "info", label, value) end
	for _, col in ipairs(row) do
		if #col > 0 and tab:CheckFlag(col) then
			local b = tab.controls.breakdown
			b.sourceData = nil
			b:SetBreakdownData(col, true)
			for _, sec in ipairs(b.shown and b.sectionList or { }) do
				if sec.label then line(sec.label, "") end
				if sec.type == "TEXT" then
					for _, l in ipairs(sec.lines) do if strip(l) ~= "" then line(l, "") end end
				elseif sec.type == "TABLE" then
					for _, r in ipairs(sec.rowList) do
						local parts = { }
						for _, c in ipairs(sec.colList) do
							local v = r[c.key] and strip(r[c.key]) or ""
							if v ~= "" then parts[#parts + 1] = (c.label and strip(c.label) ~= "" and strip(c.label) .. " " or "") .. v end
						end
						line(table.concat(parts, ", "), "")
					end
					if sec.footer then line(sec.footer, "") end
				end
			end
			b:SetBreakdownData()
		end
	end
	if n == 0 then line("Nothing more", "") end
end

-- The Tree page's power report: the passives not taken that add most to one number, for each point
-- on the way. Path of Building works out every passive within reach.
local powerDepth = 10
local function powerMenu(build)
	node(1, "m-power", "menu", "Power report: the best passives for a number")
	node(2, "powerdepth", "number", "How many points away to look", powerDepth, "Fewer is faster.", nil, function(v) powerDepth = math.max(1, num(v) or 10) end)
	for _, st in ipairs(data.powerStatList) do
		if st.stat and not st.ignoreForNodes then
			local id = "power:" .. st.stat
			node(2, id, "more", st.label, "")
			more[id] = function()
				local tab = build.calcsTab
				tab.powerStat, tab.nodePowerMaxDepth, tab.powerMax = st, powerDepth, nil
				tab:PowerBuilder()
				local list = { }
				for _, r in ipairs(build.treeTab:BuildPowerReportList(st)) do
					if not r.allocated and type(r.pathDist) == "number" and r.pathDist <= powerDepth and r.pathPower and r.pathPower > 0 then list[#list + 1] = r end
				end
				table.sort(list, function(a, b) return a.pathPower > b.pathPower end)
				for i = 1, math.min(40, #list) do
					local r = list[i]
					node(1, "p" .. i, "info", r.name, strip(r.pathPowerStr) .. " a point, " .. r.pathDist .. (r.pathDist == 1 and " point" or " points") .. " away", table.concat(r.sd or { }, ". "))
				end
				if #list == 0 then node(1, "p0", "info", "No passive that near adds to it", "") end
			end
		end
	end
end

local partyBoxes = { { "PartyMemberStats", "Party Member Stats", "editPartyMemberStats" }, { "Aura", "Auras", "editAuras" }, { "Curse", "Curses", "editCurses" },
	{ "Warcry Skills", "Warcry Skills", "editWarcries" }, { "Link Skills", "Link Skills", "editLinks" }, { "EnemyConditions", "Enemy Conditions", "enemyCond" }, { "EnemyMods", "Enemy Modifiers", "enemyMods" } }
local function partyMenu(build)
	local tab = build.partyTab
	node(1, "m-party", "menu", "Party: what others give you")
	node(2, "party:code", "paste", "Add a party member from a build code", "", "It must have been exported with support in Path of Building.", nil, function(v)
		tab.controls.importCodeIn:SetText(v, true)
		assert(tab.importCodeValid, strip(tab.importCodeDetail))
		tab.controls.importCodeGo.onClick()
	end)
	extra.party(build)
	for _, b in ipairs(partyBoxes) do
		node(2, "party:" .. b[1], "paste", b[2], tab.controls[b[3]].buf or "", "", nil, function(v)
			tab:Load({ attrib = { }, { elem = "ImportedBuffs", attrib = { name = b[1] }, (v:gsub("\\n", "\n")) } })
		end)
	end
end

local function calcsMenu(build)
	local tab = build.calcsTab
	node(1, "m-calcs", "menu", "Calculations")
	node(2, "mode", "list", "Calculation Mode", tab.input.misc_buffMode or "EFFECTIVE", "For the numbers of this page only.", buffModes, function(v) tab.input.misc_buffMode = v end)
	if not tab.calcsEnv then return end
	local actor = tab.input.showMinion and tab.calcsEnv.minion or tab.calcsEnv.player
	if tab.calcsEnv.minion then node(2, "showminion", "check", "Show Minion Stats", tab.input.showMinion and 1 or 0, "", nil, function(v) tab.input.showMinion = yes(v) end) end
	for si, section in ipairs(tab.sectionList) do
		if tab:CheckFlag(section) and not section.hasControls then
			local written = false
			for subi, sub in ipairs(section.subSection) do
				local extra = sub.data.extra and select(2, pcall(formatCalcStr, sub.data.extra, actor))
				for ri, row in ipairs(sub.data) do
					if row.label and tab:CheckFlag(row) then
						local vals = { }
						for ci, col in ipairs(row) do
							if col.format and tab:CheckFlag(col) then
								local ok, text = pcall(formatCalcStr, col.format, actor, col)
								text = ok and strip(text) or ""
								if text ~= "" then vals[#vals + 1] = text end
							end
						end
						if #vals > 0 then
							local cid = "c" .. si .. "-" .. subi .. "-" .. ri
							local behind = false
							for _, col in ipairs(row) do for _, d in ipairs(col) do if d.breakdown or d.modName then behind = true end end end
							if behind then more[cid] = function() breakdown(build, row) end end
							if not written then node(2, "c" .. si, "menu", section.subSection[1].label, type(extra) == "string" and extra or "") written = true end
							node(3, cid, behind and "more" or "info", (subi > 1 and sub.label .. ", " or "") .. row.label, table.concat(vals, ", "))
						end
					end
				end
			end
		end
	end
end

-- The Calcs page has a skill of its own: here it is always the main one.
local function calcsFollow(build)
	local grp = build.skillsTab.socketGroupList[build.mainSocketGroup]
	if not grp then return end
	build.calcsTab.input.skill_number = build.mainSocketGroup
	grp.mainActiveSkillCalcs = grp.mainActiveSkill
	for _, sk in ipairs(grp.displaySkillList or { }) do
		local src = sk.activeEffect and sk.activeEffect.srcInstance
		if src then
			for _, k in ipairs({ "skillPart", "skillStageCount", "skillMineCount", "skillMinion", "skillMinionItemSet", "skillMinionSkill" }) do src[k .. "Calcs"] = src[k] end
		end
	end
end

function writeMenu(build, quiet)
	menu, more = { }, { }
	written = { }
	local keepSay = say
	if quiet then say = function() end end
	local failed = { }
	for _, page in ipairs({ { "window", windowMenu }, { "main skill", mainSkillMenu }, { "stats", statsMenu }, { "configuration", configMenu }, { "passives", treeMenu }, { "gems", gemsMenu }, { "items", itemsMenu }, { "sets", setsMenu }, { "calculations", calcsMenu }, { "power report", powerMenu }, { "party", partyMenu }, { "notes", extra.notes }, { "compare", extra.compare }, { "import and export", extra.share }, { "search", extra.find } }) do
		if not (quiet and (page[2] == calcsMenu or page[2] == statsMenu or page[2] == extra.compare)) then
			local ok, err = pcall(page[2], build)
			if not ok then failed[#failed + 1] = page[1] .. ": " .. tostring(err) end
		end
	end
	if quiet and build.calcsTab.calcsEnv then 
		menu["mode"] = function(v) build.calcsTab.input.misc_buffMode = v end
		menu["showminion"] = function(v) build.calcsTab.input.showMinion = yes(v) end
	end
	say = keepSay
	extra.written, written = written, nil
	for _, f in ipairs(failed) do say("W\t" .. strip(f)) end
end

say("READY") out:flush()
local build, ascended, why
for line in io.stdin:lines() do
	line = line:gsub("\r", "")
	local a, b, c, d = line:match("^([^\t]*)\t?([^\t]*)\t?([^\t]*)\t?(.*)$")
	local ok, err = pcall(function()
		if a == "open" then
			showAll = false
			menu, more = { }, { }
			while __mainObject__.main.popups[1] do __mainObject__.main:ClosePopup() end
			build, ascended, why = open(readFile(b), c ~= "build", choicesOf(d))
		elseif not build then error("nothing open")
		elseif a == "set" then
			local value = line:match("^[^\t]*\t[^\t]*\t(.*)$") or ""
			if b == "main" and value == "" then why = chooseSkill(build, nil, { }, false)
			else
				assert(menu[b] or resolve(build, b), "no such option: " .. b)(value)
				if b == "main" then why = "chosen"
				elseif why ~= "chosen" and (b == "loadout" or b == "skillset") then recalc(build) why = chooseSkill(build, nil, { }, false) end
			end
		elseif a == "save" then
			assert(PobWrite(b, (assert(build:SaveDB("PoE1Access"), "it could not be saved"))), "it could not be written")
			return
		elseif a == "more" then
			assert(more[b], "nothing behind it")()
			return
		end
		calcsFollow(build)
		recalc(build)
		local bad = __mainObject__.promptMsg
		if bad then __mainObject__.promptMsg = nil error(bad) end
		numbers(build, ascended, why)
		if a ~= "open" or c ~= "quick" then writeMenu(build) end
	end)
	if not ok then put("error", strip(err):gsub("^driver:%d+: ", "")) end
	say("END") out:flush()
end
