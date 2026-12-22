-- IAM-8 / IAM-9 / IAM-10. Local UE4SS bridge mod (PukeyBridge) over atomic JSON file spool.
-- Based on PukeySlot (IAM-7). PukeyDelay and PukeySlot remain untouched as control experiments.
-- Never activate PukeyBridge alongside PukeyDelay or PukeySlot.
-- Environment variables:
--   PUKEY_IPC_DIR  : isolated spool root per game copy (default %LOCALAPPDATA%\PUKEYOnline\ipc)
--   PUKEY_MATCH_ID : match identifier (default "m1")
--   PUKEY_ROLE     : "host" (default, publishes BridgeBoardState) or "guest" (applies BridgeSyncBoard)

local fam = "GA_Fam_SelectGlass_C"
local parent = "GA_MainGameState_SelectGlassBartender_C"
local finish = "OnFinish_7256BA67498F20B43B33E483222479BB"

local POLL_INTERVAL_MS = 45
local match_id = os.getenv("PUKEY_MATCH_ID")
if not match_id or match_id == "" then match_id = "m1" end

local function get_script_dir()
    local ok, info = pcall(debug.getinfo, 1, "S")
    if ok and info and type(info.source) == "string" then
        local path = info.source:gsub("^@", "")
        local dir = path:match("^(.*)[/\\][^/\\]+$")
        if dir and dir ~= "" then return dir end
    end
    return nil
end

local function read_small_config(filename)
    local dir = get_script_dir()
    if not dir then return nil end
    local f = io.open(dir .. "\\" .. filename, "rb")
    if not f then return nil end
    local content = f:read("*a")
    f:close()
    if type(content) ~= "string" then return nil end
    content = content:gsub("^%s+", ""):gsub("%s+$", "")
    if content == "" then return nil end
    return content
end

local bridge_role = os.getenv("PUKEY_ROLE")
if not bridge_role or bridge_role == "" then
    bridge_role = read_small_config("pukey_role.txt") or "host"
end
bridge_role = bridge_role:lower()
if bridge_role ~= "host" and bridge_role ~= "guest" then bridge_role = "host" end

local function resolve_ipc_root()
    local env_dir = os.getenv("PUKEY_IPC_DIR")
    if env_dir and env_dir ~= "" then return env_dir end
    local cfg_dir = read_small_config("pukey_ipc_dir.txt")
    if cfg_dir and cfg_dir ~= "" then return cfg_dir end
    local local_app_data = os.getenv("LOCALAPPDATA") or "."
    return local_app_data .. "\\PUKEYOnline\\ipc"
end

local ipc_root = resolve_ipc_root()
local to_sidecar_dir = ipc_root .. "\\to_sidecar"
local to_bridge_dir = ipc_root .. "\\to_bridge"

local enabled = false
local candidate = nil
local held = nil
local serial = 0
local out_seq = 0
local next_in_seq = 1
local executed_history = {}   -- key -> { slot = number, glass = string }
local not_executed_history = {} -- key -> true
local last_board_state_key = nil
local last_player_selected_key = nil
local last_player_checked_key = nil
local check_ability_active = 0
local skill_select_glass_active = 0
local locked_slots = {}
local pending_locked_slots = {} -- slot_idx -> turn
local pending_sync_board = nil
local pending_sync_board_applied = false
local pending_sync_status = nil
local pending_sync_status_applied = false
local maintenance_tick_counter = 0
local equalized_game_id = nil
local perk_bonus_applied = false
local last_drink_turn = nil
local drink_calls_in_turn = 0
local last_bust_emitted_key = nil
local last_choice_id = "c1"

local function log(s)
    print("PUKEY_BRIDGE " .. tostring(s) .. "\n")
end

-- IAM-21: Optional native Steam Lobby / Overlay Invite / Valve SDR gateway (pukey_steam.dll).
-- Loaded via Lua package.loadlib from the same directory as main.lua; if absent, bridge works normally over TCP/Relay.
local steam_dll_loaded = false
local steam_fn_init = nil
local steam_fn_tick = nil
local steam_fn_create_and_invite = nil
local steam_fn_leave = nil

local function resolve_steam_dll_path()
    local candidates = {}
    local dir = get_script_dir()
    if dir and dir ~= "" then
        candidates[#candidates + 1] = dir .. "\\pukey_steam.dll"
    end
    candidates[#candidates + 1] = "ue4ss\\Mods\\PukeyBridge\\Scripts\\pukey_steam.dll"
    candidates[#candidates + 1] = "Mods\\PukeyBridge\\Scripts\\pukey_steam.dll"
    candidates[#candidates + 1] = "PUKEY_GODDESS_SHOT_TRICK\\Binaries\\Win64\\ue4ss\\Mods\\PukeyBridge\\Scripts\\pukey_steam.dll"

    for _, p in ipairs(candidates) do
        local probe = io.open(p, "rb")
        if probe then
            probe:close()
            return p
        end
    end
    return nil, table.concat(candidates, "; ")
end

local function init_steam_gateway()
    if steam_dll_loaded then return true end
    if type(package) ~= "table" or type(package.loadlib) ~= "function" then
        log("steam gateway skipped: package.loadlib unavailable")
        return false
    end

    local dll_path, tried = resolve_steam_dll_path()
    if not dll_path then
        log("steam gateway not found (tried: " .. tostring(tried) .. ")")
        return false
    end

    local fn_init, err_init = package.loadlib(dll_path, "pukey_steam_init")
    if not fn_init then
        log("steam gateway load failed (" .. dll_path .. "): " .. tostring(err_init))
        return false
    end
    local fn_tick = package.loadlib(dll_path, "pukey_steam_tick")
    local fn_invite = package.loadlib(dll_path, "pukey_steam_create_and_invite")
    local fn_leave = package.loadlib(dll_path, "pukey_steam_leave")

    steam_fn_init = fn_init
    steam_fn_tick = fn_tick
    steam_fn_create_and_invite = fn_invite
    steam_fn_leave = fn_leave

    local ok, err = pcall(steam_fn_init)
    if not ok then
        log("steam gateway init error: " .. tostring(err))
        return false
    end
    steam_dll_loaded = true
    log("steam gateway loaded (" .. dll_path .. ", F5=Create Steam Lobby & Invite Friends)")
    return true
end

local function obj_name(o)
    if o and o:IsValid() then return o:GetFullName() end
    return ""
end

local function find_obj(class, id)
    for _, o in ipairs(FindAllOf(class) or {}) do
        if obj_name(o) == id then return o end
    end
    return nil
end

local function choice_key(m, t, c)
    return tostring(m) .. "|" .. tostring(t) .. "|" .. tostring(c)
end

local function fnv1a_hex(str)
    local h = 2166136261
    for i = 1, #str do
        h = (h ~ str:byte(i)) & 0xFFFFFFFF
        h = (h * 16777619) & 0xFFFFFFFF
    end
    return string.format("%08x", h)
end

local function json_escape(s)
    s = tostring(s or "")
    s = s:gsub("\\", "\\\\")
         :gsub('"', '\\"')
         :gsub("\r", "\\r")
         :gsub("\n", "\\n")
         :gsub("\t", "\\t")
    return s
end

local function json_int_array(arr)
    local parts = {}
    for i = 1, #arr do
        parts[i] = tostring(arr[i])
    end
    return "[" .. table.concat(parts, ",") .. "]"
end

local function ensure_dir(dir)
    local probe = dir .. "\\.pukey_probe"
    local f = io.open(probe, "wb")
    if f then
        f:close()
        os.remove(probe)
        return true
    end
    pcall(os.execute, 'mkdir "' .. dir .. '" >NUL 2>&1')
    return true
end

local function send_to_sidecar(tag, json_str)
    out_seq = out_seq + 1
    local base = string.format("%010d_%06d_%s", os.time(), out_seq, tag)
    local tmp_path = to_sidecar_dir .. "\\" .. base .. ".tmp"
    local final_path = to_sidecar_dir .. "\\" .. base .. ".json"
    local ok, err = pcall(function()
        local f, open_err = io.open(tmp_path, "wb")
        if not f then error(open_err or "io.open failed") end
        f:write(json_str)
        f:flush()
        f:close()
        local renamed, ren_err = os.rename(tmp_path, final_path)
        if not renamed then
            os.remove(tmp_path)
            error(ren_err or "os.rename failed")
        end
    end)
    if not ok then
        log("spool write failed (" .. tag .. "): " .. tostring(err))
    end
end

local function publish_ready(h)
    local json = string.format(
        '{"v":0,"type":"BridgeReady","match":"%s","turn":%d,"choice":"%s","slots":%s,"busy":%d,"boardHash":"%s"}',
        json_escape(h.match), h.turn, json_escape(h.choice),
        json_int_array(h.freeSlots), h.busy, json_escape(h.boardHash)
    )
    send_to_sidecar("ready", json)
end

local function publish_confirmed(h)
    local json = string.format(
        '{"v":0,"type":"BridgeConfirmed","match":"%s","turn":%d,"choice":"%s","slot":%d,"glass":"%s","ended":true}',
        json_escape(h.match), h.turn, json_escape(h.choice),
        h.targetSlot, json_escape(h.targetGlass)
    )
    send_to_sidecar("confirmed", json)
end

local function publish_rejected(match_val, turn_val, choice_val, slot_val, reason)
    local json = string.format(
        '{"v":0,"type":"BridgeRejected","match":"%s","turn":%d,"choice":"%s","slot":%d,"reason":"%s"}',
        json_escape(match_val), turn_val, json_escape(choice_val),
        slot_val, json_escape(reason)
    )
    send_to_sidecar("rejected", json)
end

local function publish_board_expired(h, reason)
    local json = string.format(
        '{"v":0,"type":"BridgeBoardExpired","match":"%s","turn":%d,"choice":"%s","reason":"%s"}',
        json_escape(h.match), h.turn, json_escape(h.choice), json_escape(reason)
    )
    send_to_sidecar("expired", json)
end

local function publish_reconcile_result(match_val, turn_val, choice_val, status, slot_val)
    local json
    if slot_val ~= nil then
        json = string.format(
            '{"v":0,"type":"BridgeReconcileResult","match":"%s","turn":%d,"choice":"%s","status":"%s","slot":%d}',
            json_escape(match_val), turn_val, json_escape(choice_val), json_escape(status), slot_val
        )
    else
        json = string.format(
            '{"v":0,"type":"BridgeReconcileResult","match":"%s","turn":%d,"choice":"%s","status":"%s"}',
            json_escape(match_val), turn_val, json_escape(choice_val), json_escape(status)
        )
    end
    send_to_sidecar("reconcile_res", json)
end

local function publish_player_selected(turn_val, choice_val, slot_val, glass_name, board_hash)
    local json = string.format(
        '{"v":0,"type":"BridgePlayerSelected","match":"%s","turn":%d,"choice":"%s","slot":%d,"glass":"%s","boardHash":"%s"}',
        json_escape(match_id), turn_val, json_escape(choice_val),
        slot_val, json_escape(glass_name), json_escape(board_hash)
    )
    send_to_sidecar("player_sel", json)
end

local function publish_player_checked(turn_val, choice_val, slot_val, glass_name, board_hash)
    local json = string.format(
        '{"v":0,"type":"BridgePlayerChecked","match":"%s","turn":%d,"choice":"%s","slot":%d,"glass":"%s","boardHash":"%s"}',
        json_escape(match_id), turn_val, json_escape(choice_val),
        slot_val, json_escape(glass_name), json_escape(board_hash)
    )
    send_to_sidecar("player_chk", json)
end

local function publish_player_used_two_hands(turn_val, choice_val)
    local json = string.format(
        '{"v":0,"type":"BridgePlayerUsedTwoHands","match":"%s","turn":%d,"choice":"%s"}',
        json_escape(match_id), turn_val, json_escape(choice_val)
    )
    send_to_sidecar("two_hands", json)
end

local function publish_perk_applied(turn_val, choice_val, perk_id, delta_val, new_max)
    local json = string.format(
        '{"v":0,"type":"BridgePerkApplied","match":"%s","turn":%d,"choice":"%s","perk":"%s","alcoholMaxDelta":%d,"newAlcoholMax":%d}',
        json_escape(match_id), turn_val, json_escape(choice_val),
        json_escape(perk_id), delta_val, new_max
    )
    send_to_sidecar("perk_applied", json)
end

local function publish_global_rule_activated(turn_val, choice_val, rule_id, skill_item_id)
    local json = string.format(
        '{"v":0,"type":"BridgeGlobalRuleActivated","match":"%s","turn":%d,"choice":"%s","rule":"%s","skillItemId":%d}',
        json_escape(match_id), turn_val, json_escape(choice_val),
        json_escape(rule_id), skill_item_id
    )
    send_to_sidecar("global_rule", json)
end

local function publish_board_state(turn_val, choice_val, board_hash, specs)
    local items = {}
    for i = 1, #specs do
        local s = specs[i]
        items[i] = string.format(
            '{"slot":%d,"drinkId":%d,"alcohol":%d,"multiplier":%.4f,"asset":"%s"}',
            s.slot, s.drinkId, s.alcohol, s.multiplier, json_escape(s.asset)
        )
    end
    local json = string.format(
        '{"v":0,"type":"BridgeBoardState","match":"%s","turn":%d,"choice":"%s","boardHash":"%s","slots":[%s]}',
        json_escape(match_id), turn_val, json_escape(choice_val),
        json_escape(board_hash), table.concat(items, ",")
    )
    send_to_sidecar("board_state", json)
end

local function publish_turn_resolved(turn_val, choice_val, phase_str, p_alc, p_max, b_alc, b_max, p_bust, b_bust)
    local json = string.format(
        '{"v":0,"type":"BridgeTurnResolved","match":"%s","turn":%d,"choice":"%s","phase":"%s","playerAlcohol":%d,"playerAlcoholMax":%d,"bartenderAlcohol":%d,"bartenderAlcoholMax":%d,"playerBusted":%s,"bartenderBusted":%s}',
        json_escape(match_id), turn_val, json_escape(choice_val), json_escape(phase_str),
        p_alc, p_max, b_alc, b_max,
        p_bust and "true" or "false",
        b_bust and "true" or "false"
    )
    send_to_sidecar("turn_resolved", json)
end

-- Minimal strict parser for flat Sidecar -> Bridge JSON messages (v: 0).
local function parse_bridge_command(raw)
    if type(raw) ~= "string" or raw == "" then return nil end
    local v_str = raw:match('"v"%s*:%s*(%-?%d+)')
    if tonumber(v_str) ~= 0 then return nil end

    local msg_type = raw:match('"type"%s*:%s*"([^"]+)"')
    if msg_type == "BridgeEnable" or msg_type == "BridgeDisable" then
        return {
            v = 0,
            type = msg_type,
            role = raw:match('"role"%s*:%s*"([^"]+)"'),
        }
    end
    local match_val = raw:match('"match"%s*:%s*"([^"]+)"')
    local turn_str = raw:match('"turn"%s*:%s*(%-?%d+)')
    local choice_val = raw:match('"choice"%s*:%s*"([^"]+)"')
    if msg_type == "BridgeLockSlot" then
        choice_val = choice_val or ""
    end
    if not msg_type or not match_val or not turn_str or not choice_val then
        return nil
    end

    local turn_val = tonumber(turn_str)
    if not turn_val or turn_val < 0 then return nil end

    local cmd = {
        v = 0,
        type = msg_type,
        match = match_val,
        turn = turn_val,
        choice = choice_val,
    }

    if msg_type == "BridgeExecute" or msg_type == "BridgeLockSlot" then
        local slot_raw = raw:match('"slot"%s*:%s*([^,%}%s]+)')
        if not slot_raw or not slot_raw:match("^%-?%d+$") then return nil end
        cmd.slot = tonumber(slot_raw)
    elseif msg_type == "BridgeSyncBoard" then
        cmd.boardHash = raw:match('"boardHash"%s*:%s*"([^"]+)"') or ""
        local slots_body = raw:match('"slots"%s*:%s*%[(.*)%]')
        if not slots_body then return nil end
        local specs = {}
        for obj in slots_body:gmatch("%b{}") do
            local s_idx = tonumber(obj:match('"slot"%s*:%s*(%-?%d+)'))
            local d_id = tonumber(obj:match('"drinkId"%s*:%s*(%-?%d+)'))
            local alc = tonumber(obj:match('"alcohol"%s*:%s*(%-?%d+)'))
            local mult = tonumber(obj:match('"multiplier"%s*:%s*(%-?%d+%.?%d*)'))
            local asset = obj:match('"asset"%s*:%s*"([^"]*)"') or ""
            if s_idx == nil or d_id == nil or alc == nil or mult == nil then
                return nil
            end
            specs[#specs + 1] = {
                slot = s_idx,
                drinkId = d_id,
                alcohol = alc,
                multiplier = mult,
                asset = asset,
            }
        end
        if #specs ~= 3 then return nil end
        cmd.slots = specs
    elseif msg_type == "BridgeSyncDrinkerStatus" then
        local p_alc = tonumber(raw:match('"playerAlcohol"%s*:%s*(%-?%d+)'))
        local p_max = tonumber(raw:match('"playerAlcoholMax"%s*:%s*(%-?%d+)'))
        local b_alc = tonumber(raw:match('"bartenderAlcohol"%s*:%s*(%-?%d+)'))
        local b_max = tonumber(raw:match('"bartenderAlcoholMax"%s*:%s*(%-?%d+)'))
        if p_alc == nil or p_max == nil or b_alc == nil or b_max == nil then return nil end
        cmd.phase = raw:match('"phase"%s*:%s*"([^"]+)"') or "TurnResolved"
        cmd.playerAlcohol = p_alc
        cmd.playerAlcoholMax = p_max
        cmd.bartenderAlcohol = b_alc
        cmd.bartenderAlcoholMax = b_max
    end

    return cmd
end

local function snapshot_board(owner_id)
    local game = FindFirstOf("BCS_MainGameSubsystem")
    if not game or not game:IsValid() then return end
    local h = game.GlassPlacementHandler
    if not h or not h:IsValid() then return end
    local p, b = obj_name(game.Player), obj_name(game.Bartender)
    if p == "" or b == "" or p == b or #h.GlassesOnBoard ~= 3 then return end
    local b_short = b:match(" (.+)$")
    if not b_short or not owner_id:find(b_short .. "." .. fam .. "_", 1, true) then return end

    local slots = { h:GetGlassLeft(), h:GetGlassCenter(), h:GetGlassRight() }
    local parts = { obj_name(game), obj_name(h), game.CurrentPhase, game.CurrentTurn, p, b }
    local seen, occupied = {}, nil
    local free_slots = {}

    for i, g in ipairs(slots) do
        local id, who = obj_name(g), obj_name(g.SelectedBy)
        if id == "" or seen[id] or h:GetDisplayIndex(g) ~= 2 - i then return end
        seen[id] = true
        if who ~= "" then
            if who ~= p then return end
            -- Allow 1 or 2 glasses selected by Player (Two Hands).
            if occupied == nil then occupied = i - 1 end
        else
            free_slots[#free_slots + 1] = i - 1
        end
        parts[#parts + 1] = id .. "=" .. who
    end

    for i = 1, 3 do
        local id = obj_name(h.GlassesOnBoard[i])
        if not seen[id] then return end
        seen[id] = nil
    end

    if occupied ~= nil and #free_slots >= 1 then
        local fp = table.concat(parts, "|")
        return fp, fnv1a_hex(fp), slots, occupied, free_slots, game.CurrentTurn, b
    end
end

local function find_glass_slot(game, g)
    local h = game.GlassPlacementHandler
    if not h or not h:IsValid() or #h.GlassesOnBoard ~= 3 then return nil end
    local slots = { h:GetGlassLeft(), h:GetGlassCenter(), h:GetGlassRight() }
    local g_id = obj_name(g)
    if g_id == "" then return nil end
    for i, sg in ipairs(slots) do
        if obj_name(sg) == g_id then
            return i - 1, g_id
        end
    end
    return nil
end

local function read_board_layout()
    local game = FindFirstOf("BCS_MainGameSubsystem")
    if not game or not game:IsValid() then return nil end
    local h = game.GlassPlacementHandler
    if not h or not h:IsValid() then return nil end
    if #h.GlassesOnBoard ~= 3 then return nil end

    local slots = { h:GetGlassLeft(), h:GetGlassCenter(), h:GetGlassRight() }
    local specs = {}
    local fp_parts = { obj_name(game), tostring(game.CurrentTurn) }

    for i, g in ipairs(slots) do
        local gid = obj_name(g)
        if gid == "" then return nil end
        local dd = g.DrinkData
        local drink_id = 0
        local alcohol = 0
        local asset = ""
        if dd and dd:IsValid() then
            local ok_id, v_id = pcall(function() return dd.DrinkID end)
            if ok_id and type(v_id) == "number" then drink_id = v_id end
            local ok_alc, v_alc = pcall(function() return dd.Alcohol end)
            if ok_alc and type(v_alc) == "number" then alcohol = v_alc end
            asset = obj_name(dd)
        end

        local mult = 1.0
        local ok_m, v_m = pcall(function() return g.EffectToDrink.Multiplier end)
        if ok_m and type(v_m) == "number" and v_m ~= 0 then mult = v_m end

        specs[#specs + 1] = {
            slot = i - 1,
            drinkId = drink_id,
            alcohol = alcohol,
            multiplier = mult,
            asset = asset,
        }
        fp_parts[#fp_parts + 1] = gid .. ":" .. tostring(drink_id) .. ":" .. tostring(alcohol)
    end

    return fnv1a_hex(table.concat(fp_parts, "|")), game.CurrentTurn, specs
end

local function equalize_host_limits_and_publish_start(choice_val)
    if not enabled or bridge_role ~= "host" then return end
    pcall(function()
        local game = FindFirstOf("BCS_MainGameSubsystem")
        if not game or not game:IsValid() then return end
        local p_st = game.Player and game.Player:IsValid() and game.Player.DrinkerStatus or nil
        local b_st = game.Bartender and game.Bartender:IsValid() and game.Bartender.DrinkerStatus or nil
        if not p_st or not p_st:IsValid() or not b_st or not b_st:IsValid() then return end

        local gid = obj_name(game)
        local turn_val = game.CurrentTurn or 0
        if equalized_game_id ~= gid then
            equalized_game_id = gid
            local p_max = p_st.AlcoholMax or 16
            local b_max = b_st.AlcoholMax or 16
            if not perk_bonus_applied and b_max ~= p_max then
                pcall(function() b_st:SetAlcoholMax(p_max) end)
                b_max = p_max
                log("equalized host Bartender AlcoholMax to " .. tostring(p_max))
            end
            local p_alc = p_st.AlcoholCurrent or 0
            local b_alc = b_st.AlcoholCurrent or 0
            local p_bust = p_st.bBusted == true
            local b_bust = b_st.bBusted == true
            publish_turn_resolved(turn_val, choice_val or last_choice_id, "TurnStart", p_alc, p_max, b_alc, b_max, p_bust, b_bust)
        end
    end)
end

local function maybe_publish_host_board_state(choice_val)
    if not enabled or bridge_role ~= "host" then return end
    equalize_host_limits_and_publish_start(choice_val)
    local ok, board_hash, turn_val, specs = pcall(read_board_layout)
    if not ok or not board_hash or not specs then return end
    local dedup_key = tostring(turn_val) .. "|" .. board_hash
    if last_board_state_key == dedup_key then return end
    last_board_state_key = dedup_key
    log("publish BridgeBoardState turn=" .. tostring(turn_val) .. " hash=" .. board_hash)
    publish_board_state(turn_val, choice_val or last_choice_id, board_hash, specs)
end

local function apply_sync_board(cmd)
    local game = FindFirstOf("BCS_MainGameSubsystem")
    if not game or not game:IsValid() then return false end
    local h = game.GlassPlacementHandler
    if not h or not h:IsValid() or #h.GlassesOnBoard ~= 3 then return false end

    local slots = { h:GetGlassLeft(), h:GetGlassCenter(), h:GetGlassRight() }
    local by_id = {}
    local by_id_alc = {}
    local by_name = {}
    for _, dd in ipairs(FindAllOf("BCS_DrinkDataAsset") or {}) do
        if dd and dd:IsValid() then
            local ok_id, v_id = pcall(function() return dd.DrinkID end)
            local ok_alc, v_alc = pcall(function() return dd.Alcohol end)
            if ok_id and type(v_id) == "number" then
                by_id[v_id] = dd
                if ok_alc and type(v_alc) == "number" then
                    by_id_alc[tostring(v_id) .. ":" .. tostring(v_alc)] = dd
                end
            end
            by_name[obj_name(dd)] = dd
        end
    end

    local applied = 0
    for _, spec in ipairs(cmd.slots) do
        local g = slots[spec.slot + 1]
        if g and g:IsValid() then
            local target_dd = (spec.asset ~= "" and by_name[spec.asset])
                or by_id_alc[tostring(spec.drinkId) .. ":" .. tostring(spec.alcohol)]
                or by_id[spec.drinkId]
            local effective_mult = spec.multiplier
            if target_dd then
                local ok_set, err_set = pcall(function()
                    g.DrinkData = target_dd
                end)
                if ok_set then
                    applied = applied + 1
                else
                    log("sync_board failed setting DrinkData on slot " .. tostring(spec.slot) .. ": " .. tostring(err_set))
                end
                local ok_ba, base_alc = pcall(function() return target_dd.Alcohol end)
                if ok_ba and type(base_alc) == "number" and base_alc > 0 and spec.alcohol >= 0 and base_alc ~= spec.alcohol then
                    effective_mult = spec.multiplier * (spec.alcohol / base_alc)
                    log("sync_board adjusted multiplier slot=" .. tostring(spec.slot) .. " hostAlc=" .. tostring(spec.alcohol) .. " localBase=" .. tostring(base_alc) .. " mult=" .. string.format("%.4f", effective_mult))
                end
            else
                log("sync_board missing DrinkDataAsset for slot=" .. tostring(spec.slot) .. " drinkId=" .. tostring(spec.drinkId))
            end
            pcall(function()
                g.EffectToDrink.Multiplier = effective_mult
            end)
        end
    end

    log("applied BridgeSyncBoard hash=" .. tostring(cmd.boardHash) .. " applied=" .. tostring(applied) .. "/3")
    return applied == 3
end

local function handle_sync_board(cmd)
    pending_sync_board = {
        cmd = cmd,
        applied_before_take = false,
    }
    local ok, applied = pcall(apply_sync_board, cmd)
    pending_sync_board_applied = (ok and applied == true)
end

local function apply_sync_drinker_status(cmd, include_current)
    local game = FindFirstOf("BCS_MainGameSubsystem")
    if not game or not game:IsValid() then return false end
    local p_st = game.Player and game.Player:IsValid() and game.Player.DrinkerStatus or nil
    local b_st = game.Bartender and game.Bartender:IsValid() and game.Bartender.DrinkerStatus or nil
    if not p_st or not p_st:IsValid() or not b_st or not b_st:IsValid() then return false end

    pcall(function() p_st:SetAlcoholMax(cmd.playerAlcoholMax) end)
    pcall(function() b_st:SetAlcoholMax(cmd.bartenderAlcoholMax) end)
    if include_current then
        pcall(function() p_st:SetCurrentAlcohol(cmd.playerAlcohol, false) end)
        pcall(function() b_st:SetCurrentAlcohol(cmd.bartenderAlcohol, false) end)
    end

    log("applied BridgeSyncDrinkerStatus phase=" .. tostring(cmd.phase) .. " current=" .. tostring(include_current) .. " turn=" .. tostring(cmd.turn) .. " Player=" .. tostring(cmd.playerAlcohol) .. "/" .. tostring(cmd.playerAlcoholMax) .. " Bartender=" .. tostring(cmd.bartenderAlcohol) .. "/" .. tostring(cmd.bartenderAlcoholMax))
    return true
end

local function try_apply_pending_sync_status()
    local cmd = pending_sync_status
    if not cmd then return false end
    if cmd.phase == "TurnStart" or cmd.phase == "GlobalRuleUpdated" or cmd.phase == "ReconnectSync" then
        local ok, applied = pcall(apply_sync_drinker_status, cmd, true)
        if ok and applied == true then
            pending_sync_status_applied = true
            return true
        end
        return false
    end
    if cmd.phase == "PerkUpdated" then
        -- Apply updated AlcoholMax immediately (without overwriting mid-turn AlcoholCurrent).
        perk_bonus_applied = true
        local ok, applied = pcall(apply_sync_drinker_status, cmd, false)
        if ok and applied == true then
            pending_sync_status_applied = true
            return true
        end
        return false
    end
    -- Only overwrite AlcoholCurrent immediately if Guest has already finished Drink for this turn;
    -- otherwise defer AlcoholCurrent until Drink post-hook so Guest Drink doesn't add on top (double effect).
    local guest_drank_this_turn = (last_drink_turn == cmd.turn and drink_calls_in_turn >= 2)
    local ok, applied = pcall(apply_sync_drinker_status, cmd, guest_drank_this_turn)
    if ok and applied == true and guest_drank_this_turn then
        pending_sync_status_applied = true
        return true
    end
    return false
end

local function handle_sync_drinker_status(cmd)
    pending_sync_status = cmd
    pending_sync_status_applied = false
    try_apply_pending_sync_status()
end

local function handle_execute(cmd)
    local k = choice_key(cmd.match, cmd.turn, cmd.choice)
    if executed_history[k] then
        log("duplicate execute ignored (already executed): " .. k)
        return
    end

    local h = held
    if not h or cmd.match ~= h.match or cmd.turn ~= h.turn or cmd.choice ~= h.choice then
        -- Two Hands extra selection for Bartender: GA_Fam_SelectGlass_C only runs once per turn,
        -- so a 2nd BridgeExecute in the same turn selects the remaining free glass directly via g:Select(Bartender).
        if not h and cmd.match == match_id and cmd.slot ~= nil and cmd.slot >= 0 and cmd.slot <= 2 then
            local game = FindFirstOf("BCS_MainGameSubsystem")
            local handler = game and game:IsValid() and game.GlassPlacementHandler or nil
            local bartender = game and game:IsValid() and game.Bartender or nil
            if game and game:IsValid() and handler and handler:IsValid() and bartender and bartender:IsValid() and (game.CurrentTurn or 0) == cmd.turn then
                local b_slots = { handler:GetGlassLeft(), handler:GetGlassCenter(), handler:GetGlassRight() }
                local extra_g = b_slots[cmd.slot + 1]
                if extra_g and extra_g:IsValid() and obj_name(extra_g.SelectedBy) == "" then
                    local ok_ex, ex_err = pcall(function() extra_g:Select(bartender) end)
                    if ok_ex and obj_name(extra_g.SelectedBy) == obj_name(bartender) then
                        local g_name = obj_name(extra_g)
                        executed_history[k] = { slot = cmd.slot, glass = g_name }
                        log("direct TwoHands extra execute " .. k .. " slot=" .. tostring(cmd.slot) .. " glass=" .. g_name)
                        local json = string.format(
                            '{"v":0,"type":"BridgeConfirmed","match":"%s","turn":%d,"choice":"%s","slot":%d,"glass":"%s","ended":true}',
                            json_escape(cmd.match), cmd.turn, json_escape(cmd.choice), cmd.slot, json_escape(g_name)
                        )
                        send_to_sidecar("confirmed", json)
                        return
                    else
                        log("direct TwoHands extra execute failed for " .. k .. ": " .. tostring(ex_err))
                    end
                end
            end
        end

        log("stale execute: " .. k)
        not_executed_history[k] = true
        publish_rejected(cmd.match, cmd.turn, cmd.choice, cmd.slot, "stale")
        return
    end

    if h.reserved then
        log("duplicate execute ignored (already reserved): " .. k .. " slot=" .. tostring(cmd.slot))
        return
    end

    local ok, fp, _, slots, busy, _, _, bartender_id = pcall(snapshot_board, h.owner)
    local owner = find_obj(fam, h.owner)
    if not ok or fp ~= h.board or not owner or not find_obj(parent, h.parent) then
        held = nil
        not_executed_history[k] = true
        log("board expired before execute: " .. k)
        publish_rejected(cmd.match, cmd.turn, cmd.choice, cmd.slot, "board_expired")
        publish_board_expired(h, "board_changed_or_ended")
        return
    end

    local g = (cmd.slot >= 0 and cmd.slot <= 2) and slots[cmd.slot + 1] or nil
    if not g or obj_name(g.SelectedBy) ~= "" then
        log("unavailable slot " .. tostring(cmd.slot) .. " for " .. k)
        publish_rejected(cmd.match, cmd.turn, cmd.choice, cmd.slot, "unavailable")
        return
    end

    -- Atomically reserve before invoking game methods.
    h.reserved = true
    h.targetSlot = cmd.slot
    h.targetGlass = obj_name(g)
    h.bartender = bartender_id
    h.selectVerified = false
    h.endedVerified = false
    h.confirmedSent = false

    log("executing " .. k .. " slot=" .. tostring(cmd.slot) .. " glass=" .. h.targetGlass)

    local ok_sel, sel_err = pcall(function()
        owner:Select(g)
    end)
    if not ok_sel then
        log("Select failed for " .. k .. ": " .. tostring(sel_err))
        return
    end

    local selected_by = obj_name(g.SelectedBy)
    if selected_by ~= bartender_id then
        log("Select verification failed for " .. k .. ": SelectedBy=" .. selected_by .. " expected=" .. bartender_id)
        return
    end

    h.selectVerified = true

    local ok_end, end_err = pcall(function()
        owner:K2_EndAbility()
    end)
    if not ok_end then
        log("K2_EndAbility failed for " .. k .. ": " .. tostring(end_err))
    end
end

local function handle_reconcile(cmd)
    local k = choice_key(cmd.match, cmd.turn, cmd.choice)
    local exec_rec = executed_history[k]
    if exec_rec then
        log("reconcile " .. k .. " -> executed slot=" .. tostring(exec_rec.slot))
        publish_reconcile_result(cmd.match, cmd.turn, cmd.choice, "executed", exec_rec.slot)
        return
    end

    local h = held
    if h and h.match == cmd.match and h.turn == cmd.turn and h.choice == cmd.choice and not h.reserved then
        log("reconcile " .. k .. " -> not_executed (still open)")
        publish_reconcile_result(cmd.match, cmd.turn, cmd.choice, "not_executed", nil)
        return
    end

    if not_executed_history[k] then
        log("reconcile " .. k .. " -> not_executed (history)")
        publish_reconcile_result(cmd.match, cmd.turn, cmd.choice, "not_executed", nil)
        return
    end

    log("reconcile " .. k .. " -> unknown")
    publish_reconcile_result(cmd.match, cmd.turn, cmd.choice, "unknown", nil)
end

local function handle_release_ai(cmd)
    local h = held
    if not h or h.match ~= cmd.match or h.turn ~= cmd.turn or h.choice ~= cmd.choice then
        return
    end
    if h.reserved then
        log("release_ai ignored (already reserved): " .. h.choice)
        return
    end

    local k = choice_key(h.match, h.turn, h.choice)
    not_executed_history[k] = true
    held = nil
    publish_board_expired(h, "released_to_ai")

    local owner = find_obj(fam, h.owner)
    local ok, fp = pcall(snapshot_board, h.owner)
    if owner and find_obj(parent, h.parent) and ok and fp == h.board then
        owner[finish](owner)
        log("released to AI: " .. k)
    end
end

local function unlock_slot(slot_idx)
    pending_locked_slots[slot_idx] = nil
    local g = locked_slots[slot_idx]
    locked_slots[slot_idx] = nil
    if g and g:IsValid() then
        pcall(function() g:SetActorEnableCollision(true) end)
        pcall(function() g:SetShuffleBrightness(1.0) end)
    end
end

local function unlock_all_slots(clear_pending)
    if clear_pending ~= false then
        pending_locked_slots = {}
    end
    for slot_idx, g in pairs(locked_slots) do
        locked_slots[slot_idx] = nil
        if g and g:IsValid() then
            pcall(function() g:SetActorEnableCollision(true) end)
            pcall(function() g:SetShuffleBrightness(1.0) end)
        end
    end
end

local function clear_stale_locks(current_turn)
    if type(current_turn) ~= "number" then return end
    for slot_idx, lock_turn in pairs(pending_locked_slots) do
        if type(lock_turn) == "number" and lock_turn < current_turn then
            unlock_slot(slot_idx)
        end
    end
end

local function reapply_locked_slots()
    if not enabled or check_ability_active > 0 or skill_select_glass_active > 0 then return end
    if next(pending_locked_slots) == nil then return end

    local game = FindFirstOf("BCS_MainGameSubsystem")
    if not game or not game:IsValid() then return end
    local h = game.GlassPlacementHandler
    if not h or not h:IsValid() or #h.GlassesOnBoard ~= 3 then return end

    local cur_turn = game.CurrentTurn or 0
    local player_id = obj_name(game.Player)
    local slots = { h:GetGlassLeft(), h:GetGlassCenter(), h:GetGlassRight() }

    for slot_idx, lock_turn in pairs(pending_locked_slots) do
        if type(lock_turn) == "number" and cur_turn > lock_turn then
            unlock_slot(slot_idx)
        else
            local g = slots[slot_idx + 1]
            if g and g:IsValid() then
                if player_id == "" or obj_name(g.SelectedBy) ~= player_id then
                    pcall(function() g:SetActorEnableCollision(false) end)
                    pcall(function() g:SetShuffleBrightness(0.25) end)
                    locked_slots[slot_idx] = g
                end
            end
        end
    end
end

local function handle_lock_slot(cmd)
    if not enabled or cmd.slot == nil or cmd.slot < 0 or cmd.slot > 2 then return end
    pending_locked_slots[cmd.slot] = cmd.turn or 0
    reapply_locked_slots()
    log("locked opponent slot=" .. tostring(cmd.slot) .. " turn=" .. tostring(cmd.turn))
end

local function enable_bridge(explicit_role, reason)
    local r = explicit_role
    if not r or r == "" then
        r = read_small_config("pukey_role.txt")
    end
    if r and r ~= "" then
        r = r:lower()
        if r == "host" or r == "guest" then
            bridge_role = r
        end
    end
    enabled = true
    log("enabled (" .. tostring(reason) .. ", role=" .. bridge_role .. ", ipc=" .. ipc_root .. ", match=" .. match_id .. ")")
    maybe_publish_host_board_state(last_choice_id)
end

local function disable_bridge(reason)
    enabled = false
    check_ability_active = 0
    skill_select_glass_active = 0
    unlock_all_slots(true)
    equalized_game_id = nil
    last_board_state_key = nil
    last_player_selected_key = nil
    last_player_checked_key = nil
    last_bust_emitted_key = nil
    last_drink_turn = nil
    drink_calls_in_turn = 0
    executed_history = {}
    not_executed_history = {}
    pending_sync_board = nil
    pending_sync_board_applied = false
    pending_sync_status = nil
    pending_sync_status_applied = false
    perk_bonus_applied = false
    log("disabled (" .. tostring(reason) .. ")")
    local h = held
    if not h or h.reserved then return end
    held = nil
    local k = choice_key(h.match, h.turn, h.choice)
    not_executed_history[k] = true
    publish_board_expired(h, reason)
    local owner = find_obj(fam, h.owner)
    local ok, fp = pcall(snapshot_board, h.owner)
    if owner and find_obj(parent, h.parent) and ok and fp == h.board then
        owner[finish](owner)
    end
end

local function dispatch_command_in_game_thread(cmd)
    if cmd.type == "BridgeEnable" then
        enable_bridge(cmd.role, "auto_sidecar")
    elseif cmd.type == "BridgeDisable" then
        disable_bridge("disabled_by_sidecar")
    elseif cmd.type == "BridgeExecute" then
        unlock_slot(cmd.slot)
        handle_execute(cmd)
    elseif cmd.type == "BridgeReconcile" then
        handle_reconcile(cmd)
    elseif cmd.type == "BridgeReleaseAi" then
        handle_release_ai(cmd)
    elseif cmd.type == "BridgeSyncBoard" then
        handle_sync_board(cmd)
    elseif cmd.type == "BridgeSyncDrinkerStatus" then
        handle_sync_drinker_status(cmd)
    elseif cmd.type == "BridgeLockSlot" then
        handle_lock_slot(cmd)
    end
end

local function try_consume_seq_file(seq_num)
    local path = string.format("%s\\%06d.json", to_bridge_dir, seq_num)
    local f = io.open(path, "rb")
    if not f then return false end
    local raw = f:read("*a")
    f:close()
    os.remove(path)

    local cmd = parse_bridge_command(raw)
    if cmd then
        ExecuteInGameThread(function()
            dispatch_command_in_game_thread(cmd)
        end)
    else
        log("ignored malformed command file: " .. path)
    end
    return true
end

local function read_latest_in_seq()
    local f = io.open(to_bridge_dir .. "\\latest.seq", "rb")
    if not f then return nil end
    local raw = f:read("*a")
    f:close()
    if type(raw) ~= "string" then return nil end
    local n = tonumber(raw:match("%d+"))
    if n and n >= 1 then return math.floor(n) end
    return nil
end

local function poll_to_bridge()
    local consumed = 0
    while consumed < 16 do
        if try_consume_seq_file(next_in_seq) then
            next_in_seq = next_in_seq + 1
            consumed = consumed + 1
        else
            local found = false
            local latest = read_latest_in_seq()

            if latest ~= nil then
                -- Handle Sidecar restart / ClearSpool resetting sequence below next_in_seq.
                if latest < next_in_seq - 1 then
                    next_in_seq = 1
                end
                if latest >= next_in_seq then
                    local scan_limit = math.min(latest, next_in_seq + 64)
                    for s = next_in_seq, scan_limit do
                        if try_consume_seq_file(s) then
                            next_in_seq = s + 1
                            consumed = consumed + 1
                            found = true
                            break
                        end
                    end
                    if not found then
                        -- Advance past already-deleted / stale sequence numbers so restarted Lua catches up.
                        next_in_seq = scan_limit + 1
                        if scan_limit < latest then
                            found = true
                        end
                    end
                end
            else
                -- Fallback without latest.seq: check Sidecar reset to 1, then bounded forward probe for restarted Lua.
                if next_in_seq > 1 and try_consume_seq_file(1) then
                    next_in_seq = 2
                    consumed = consumed + 1
                    found = true
                else
                    for s = next_in_seq + 1, next_in_seq + 32 do
                        if try_consume_seq_file(s) then
                            next_in_seq = s + 1
                            consumed = consumed + 1
                            found = true
                            break
                        end
                    end
                end
            end

            if not found then
                break
            end
        end
    end
end

local function bind_key(key, fn)
    RegisterKeyBind(key, function()
        ExecuteInGameThread(fn)
    end)
end

ensure_dir(ipc_root)
ensure_dir(to_sidecar_dir)
ensure_dir(to_bridge_dir)

ExecuteInGameThread(function()
    RegisterHook("/Script/GameplayAbilities.AbilityTask_WaitDelay:WaitDelay",
        function() end, function(_, result, ability)
            if held then return end
            local id = obj_name(ability:get())
            if id:match("^" .. fam .. " ") then
                candidate = { owner = id, task = obj_name(result:get()) }
            end
        end)

    RegisterHook("/Script/Bacchus.BCS_AbilityTask_WaitAbilityEnd:WaitAbilityEnd",
        function(_, caller, waited)
            local h = candidate
            if not h or obj_name(waited:get()) ~= h.owner then return end
            candidate = nil
            h.parent = obj_name(caller:get())
            if not h.parent:match("^" .. parent .. " ") then return end

            local task = find_obj("AbilityTask_WaitDelay", h.task)
            if not task or not waited:get()[finish] then
                return log("wait task or OnFinish unavailable")
            end
            if not enabled then
                return log("control (bridge disabled)")
            end

            local ok, fp, board_hash, _, busy, free_slots, turn = pcall(snapshot_board, h.owner)
            if not ok or not fp or not waited:get().Select then
                return log("unsupported board state: " .. tostring(fp))
            end

            serial = serial + 1
            h.board = fp
            h.boardHash = board_hash
            h.match = match_id
            h.turn = turn
            h.choice = "c" .. tostring(serial)
            last_choice_id = h.choice
            h.busy = busy
            h.freeSlots = free_slots
            h.reserved = false

            task:EndTask()
            held = h
            maybe_publish_host_board_state(h.choice)
            log("held " .. h.choice .. " turn=" .. tostring(turn) .. " busy=" .. tostring(busy) .. " free=" .. json_int_array(free_slots))
            publish_ready(h)
        end)

    RegisterHook("/Script/Bacchus.BCS_GlassPlacementHandler:Shuffle",
        function() end,
        function()
            if not enabled then return end
            drink_calls_in_turn = 0
            check_ability_active = 0
            skill_select_glass_active = 0
            last_player_checked_key = nil
            local cur_turn = nil
            pcall(function()
                local game = FindFirstOf("BCS_MainGameSubsystem")
                if game and game:IsValid() then cur_turn = game.CurrentTurn end
            end)
            -- Only clear locks from earlier turns; keep & re-apply current-turn locks if opponent already selected.
            if cur_turn ~= nil then
                clear_stale_locks(cur_turn)
            else
                unlock_all_slots(false)
            end
            if bridge_role == "host" then
                maybe_publish_host_board_state(last_choice_id)
            else
                if pending_sync_status and not pending_sync_status_applied then
                    try_apply_pending_sync_status()
                end
                if pending_sync_board then
                    pending_sync_board.applied_before_take = false
                    local ok, applied = pcall(apply_sync_board, pending_sync_board.cmd)
                    pending_sync_board_applied = (ok and applied == true)
                end
            end
            reapply_locked_slots()
        end)

    RegisterHook("/Script/Bacchus.BCS_AbilitySystemFunctionLibrary:GiveAbilityAndActivateOnceWithEventData",
        function(_, _, ability_class_ctx)
            pcall(function()
                local cls = ability_class_ctx and ability_class_ctx:get() or nil
                local cls_name = obj_name(cls)
                if cls_name:find("GA_SkillEffect_SelectGlass_", 1, true) then
                    skill_select_glass_active = skill_select_glass_active + 1
                    log("SkillEffect SelectGlass activated (" .. cls_name .. ", active=" .. tostring(skill_select_glass_active) .. ")")
                end
                if cls_name:find("CheckGlassAlcohol", 1, true) then
                    check_ability_active = check_ability_active + 1
                    log("CheckGlassAlcohol activated (active=" .. tostring(check_ability_active) .. ")")
                    -- Ensure Guest has authoritative DrinkData applied before CheckGlassAlcohol reveals a glass.
                    if enabled and bridge_role == "guest" and pending_sync_board then
                        pcall(apply_sync_board, pending_sync_board.cmd)
                    end
                end
                if cls_name:find("GA_SkillEffect_SelectGlassTwice_C", 1, true) and not cls_name:find("_Fam", 1, true) then
                    log("SelectGlassTwice activated (" .. cls_name .. ")")
                    if enabled then
                        local game = FindFirstOf("BCS_MainGameSubsystem")
                        local turn_val = (game and game:IsValid() and game.CurrentTurn) or 0
                        publish_player_used_two_hands(turn_val, last_choice_id)
                    end
                end
                local bust_phase = nil
                if cls_name:find("GA_MainGameState_BustBoth_C", 1, true) then
                    bust_phase = "BustBoth"
                elseif cls_name:find("GA_MainGameState_BustBartender_C", 1, true) then
                    bust_phase = "BustBartender"
                elseif cls_name:find("GA_MainGameState_BustPlayer_C", 1, true) then
                    bust_phase = "BustPlayer"
                end
                if bust_phase then
                    check_ability_active = 0
                    skill_select_glass_active = 0
                    unlock_all_slots()
                    log("match bust state activated: " .. bust_phase .. " (" .. cls_name .. ")")
                    if enabled then
                        local game = FindFirstOf("BCS_MainGameSubsystem")
                        if game and game:IsValid() then
                            local p_st = game.Player and game.Player:IsValid() and game.Player.DrinkerStatus or nil
                            local b_st = game.Bartender and game.Bartender:IsValid() and game.Bartender.DrinkerStatus or nil
                            if p_st and p_st:IsValid() and b_st and b_st:IsValid() then
                                local turn_val = game.CurrentTurn or 0
                                local bkey = obj_name(game) .. "|" .. tostring(turn_val) .. "|" .. bust_phase
                                if last_bust_emitted_key ~= bkey then
                                    last_bust_emitted_key = bkey
                                    local p_alc = p_st.AlcoholCurrent or 0
                                    local p_max = p_st.AlcoholMax or 16
                                    local b_alc = b_st.AlcoholCurrent or 0
                                    local b_max = b_st.AlcoholMax or 16
                                    local p_bust = (p_st.bBusted == true) or (p_alc >= p_max) or (bust_phase == "BustPlayer") or (bust_phase == "BustBoth")
                                    local b_bust = (b_st.bBusted == true) or (b_alc >= b_max) or (bust_phase == "BustBartender") or (bust_phase == "BustBoth")
                                    log("publishing final bust snapshot phase=" .. bust_phase .. " Player=" .. tostring(p_alc) .. "/" .. tostring(p_max) .. " Bartender=" .. tostring(b_alc) .. "/" .. tostring(b_max))
                                    publish_turn_resolved(turn_val, last_choice_id, bust_phase, p_alc, p_max, b_alc, b_max, p_bust, b_bust)
                                end
                            end
                        end
                    end
                end
            end)
        end)

    -- Observation-only hook for IAM-13 / IAM-17: winner's GA_MainGameState_BustBartender_C transitions into Bar (SearchMode),
    -- while loser's GA_MainGameState_BustPlayer_C restarts the fight when LP > 0. Hard-blocking SearchMode without unwinding
    -- BustBartender UMG/camera state risks soft-locking the winner; unified rematch flow is deferred to IAM-17.
    pcall(function()
        RegisterHook("/Script/Bacchus.BCS_SearchModeSubsystem:Start",
            function(_, b_win_ctx, b_event_ctx)
                if not enabled then return end
                local b_win = b_win_ctx and b_win_ctx:get()
                local b_ev = b_event_ctx and b_event_ctx:get()
                log("SearchModeSubsystem:Start (bar transition) bWin=" .. tostring(b_win) .. " bEventScene=" .. tostring(b_ev))
            end)
    end)

    RegisterHook("/Script/Bacchus.BCS_DrinkerStatusComponent:AddAlcoholMax",
        function() end,
        function(status_ctx, value_ctx)
            if not enabled then return end
            pcall(function()
                local st = status_ctx:get()
                if not st or not st:IsValid() then return end
                local delta = value_ctx and value_ctx:get() or 0
                if type(delta) ~= "number" or delta <= 0 then return end

                local game = FindFirstOf("BCS_MainGameSubsystem")
                if not game or not game:IsValid() then return end
                local p_st = game.Player and game.Player:IsValid() and game.Player.DrinkerStatus or nil
                if not p_st or not p_st:IsValid() then return end
                if obj_name(st) ~= obj_name(p_st) then return end

                perk_bonus_applied = true
                local new_max = p_st.AlcoholMax or 16
                local turn_val = game.CurrentTurn or 0
                log("AddAlcoholMax on local Player: delta=+" .. tostring(delta) .. " newMax=" .. tostring(new_max))
                publish_perk_applied(turn_val, last_choice_id, "DemonLiver", delta, new_max)
            end)
        end)

    RegisterHook("/Script/Bacchus.BCS_MainGameSubsystem:ApplyFamSkill",
        function() end,
        function(_, fam_skill_ctx)
            if not enabled or bridge_role ~= "host" then return end
            pcall(function()
                local skill = fam_skill_ctx and fam_skill_ctx:get() or nil
                if not skill or not skill:IsValid() then return end
                local ok_id, skill_id = pcall(function() return skill.SkillItemID end)
                if not ok_id or type(skill_id) ~= "number" then return end

                local game = FindFirstOf("BCS_MainGameSubsystem")
                local turn_val = (game and game:IsValid() and game.CurrentTurn) or 0
                log("ApplyFamSkill on host: skillItemId=" .. tostring(skill_id) .. " asset=" .. obj_name(skill))
                if skill_id == 19 then
                    publish_global_rule_activated(turn_val, last_choice_id, "TrickTax", skill_id)
                end
            end)
        end)

    RegisterHook("/Script/Bacchus.BCS_Glass:OpenToPlayer",
        function()
            if not enabled then return end
            -- Guarantee Guest sees Host's authoritative DrinkData before OpenToPlayer reveals the glass.
            if bridge_role == "guest" and pending_sync_board then
                pcall(apply_sync_board, pending_sync_board.cmd)
            end
        end,
        function(glass_ctx)
            if not enabled or check_ability_active <= 0 then return end
            local ok = pcall(function()
                local g = glass_ctx:get()
                if not g or not g:IsValid() then return end

                local game = FindFirstOf("BCS_MainGameSubsystem")
                if not game or not game:IsValid() then return end

                local slot_idx, g_id = find_glass_slot(game, g)
                if slot_idx == nil then return end

                local board_hash = "unknown"
                local ok_lay, lay_hash = pcall(read_board_layout)
                if ok_lay and lay_hash then board_hash = lay_hash end

                local turn_val = game.CurrentTurn or 0
                local dedup = tostring(turn_val) .. "|" .. board_hash .. "|" .. tostring(slot_idx)
                if last_player_checked_key == dedup then return end
                last_player_checked_key = dedup

                maybe_publish_host_board_state(last_choice_id)
                log("player checked slot=" .. tostring(slot_idx) .. " turn=" .. tostring(turn_val) .. " glass=" .. g_id)
                publish_player_checked(turn_val, last_choice_id, slot_idx, g_id, board_hash)
            end)
            if not ok then
                log("BCS_Glass:OpenToPlayer hook error")
            end
        end)

    RegisterHook("/Script/Bacchus.BCS_Glass:Select",
        function() end,
        function(glass_ctx, selector_ctx)
            if not enabled then return end
            local ok = pcall(function()
                if check_ability_active > 0 or skill_select_glass_active > 0 then
                    log("ignored temporary BCS_Glass:Select during skill effect (check=" .. tostring(check_ability_active) .. ", skill=" .. tostring(skill_select_glass_active) .. ")")
                    return
                end

                local g = glass_ctx:get()
                local sel = selector_ctx:get()
                if not g or not g:IsValid() or not sel or not sel:IsValid() then return end

                local game = FindFirstOf("BCS_MainGameSubsystem")
                if not game or not game:IsValid() then return end
                local player_id = obj_name(game.Player)
                if player_id == "" or obj_name(sel) ~= player_id then return end
                if obj_name(g.SelectedBy) ~= player_id then return end

                local slot_idx, g_id = find_glass_slot(game, g)
                if slot_idx == nil then return end

                local board_hash = "unknown"
                local ok_lay, lay_hash = pcall(read_board_layout)
                if ok_lay and lay_hash then board_hash = lay_hash end

                local turn_val = game.CurrentTurn or 0
                local dedup = tostring(turn_val) .. "|" .. board_hash .. "|" .. tostring(slot_idx)
                if last_player_selected_key == dedup then return end
                last_player_selected_key = dedup

                maybe_publish_host_board_state(last_choice_id)
                log("player selected slot=" .. tostring(slot_idx) .. " turn=" .. tostring(turn_val) .. " glass=" .. g_id)
                publish_player_selected(turn_val, last_choice_id, slot_idx, g_id, board_hash)
            end)
            if not ok then
                log("BCS_Glass:Select hook error")
            end
        end)

    RegisterHook("/Script/Bacchus.BCS_GlassPlacementHandler:TakeSelectedGlass",
        function()
            if not enabled then return end
            if pending_sync_board and not pending_sync_board.applied_before_take then
                pending_sync_board.applied_before_take = true
                pcall(apply_sync_board, pending_sync_board.cmd)
            end
        end)

    RegisterHook("/Script/Bacchus.BCS_DrinkerStatusComponent:Drink",
        function() end,
        function()
            if not enabled then return end
            pcall(function()
                local game = FindFirstOf("BCS_MainGameSubsystem")
                if not game or not game:IsValid() then return end
                local p_st = game.Player and game.Player:IsValid() and game.Player.DrinkerStatus or nil
                local b_st = game.Bartender and game.Bartender:IsValid() and game.Bartender.DrinkerStatus or nil
                if not p_st or not p_st:IsValid() or not b_st or not b_st:IsValid() then return end

                local turn_val = game.CurrentTurn or 0
                if last_drink_turn ~= turn_val then
                    last_drink_turn = turn_val
                    drink_calls_in_turn = 0
                end
                drink_calls_in_turn = drink_calls_in_turn + 1

                local p_alc = p_st.AlcoholCurrent or 0
                local p_max = p_st.AlcoholMax or 100
                local b_alc = b_st.AlcoholCurrent or 0
                local b_max = b_st.AlcoholMax or 100
                local p_bust = (p_st.bBusted == true) or (p_alc >= p_max)
                local b_bust = (b_st.bBusted == true) or (b_alc >= b_max)

                log("Drink#" .. tostring(drink_calls_in_turn) .. " turn=" .. tostring(turn_val) .. " Player=" .. tostring(p_alc) .. "/" .. tostring(p_max) .. " Bartender=" .. tostring(b_alc) .. "/" .. tostring(b_max))

                -- A bust on the first Drink can still become a draw. Explicit Bust states publish separately.
                if drink_calls_in_turn >= 2 then
                    check_ability_active = 0
                    skill_select_glass_active = 0
                    unlock_all_slots()
                    last_player_checked_key = nil
                    if pending_sync_status and pending_sync_status.phase ~= "TurnStart" and pending_sync_status.turn == turn_val then
                        local ok_s, applied_s = pcall(apply_sync_drinker_status, pending_sync_status, true)
                        if ok_s and applied_s == true then pending_sync_status_applied = true end
                        p_alc = p_st.AlcoholCurrent or p_alc
                        p_max = p_st.AlcoholMax or p_max
                        b_alc = b_st.AlcoholCurrent or b_alc
                        b_max = b_st.AlcoholMax or b_max
                        p_bust = (p_st.bBusted == true) or (p_alc >= p_max)
                        b_bust = (b_st.bBusted == true) or (b_alc >= b_max)
                    end
                    log("turn resolved turn=" .. tostring(turn_val) .. " Player=" .. tostring(p_alc) .. "/" .. tostring(p_max) .. " Bartender=" .. tostring(b_alc) .. "/" .. tostring(b_max))
                    publish_turn_resolved(turn_val, last_choice_id, "TurnResolved", p_alc, p_max, b_alc, b_max, p_bust, b_bust)
                end
            end)
        end)

    RegisterHook("/Script/GameplayAbilities.GameplayAbility:K2_EndAbility", function(ctx)
        local id = obj_name(ctx:get())
        if id:find("GA_SkillEffect_SelectGlass_", 1, true) then
            if skill_select_glass_active > 0 then
                skill_select_glass_active = skill_select_glass_active - 1
            end
            log("SkillEffect SelectGlass ended (" .. id .. ", active=" .. tostring(skill_select_glass_active) .. ")")
            if enabled and bridge_role == "host" and not id:find("CheckGlassAlcohol", 1, true) then
                -- Re-publish board state so Guest receives updated Multiplier/DrinkData (e.g. Cooling/Doping/Coinflip).
                last_board_state_key = nil
                maybe_publish_host_board_state(last_choice_id)
            end
            if enabled and skill_select_glass_active == 0 and check_ability_active == 0 then
                reapply_locked_slots()
            end
        end
        if id:find("CheckGlassAlcohol", 1, true) then
            if check_ability_active > 0 then
                check_ability_active = check_ability_active - 1
            end
            log("CheckGlassAlcohol ended (active=" .. tostring(check_ability_active) .. ")")
            if enabled and check_ability_active == 0 and skill_select_glass_active == 0 then
                reapply_locked_slots()
            end
        end

        if not held and not candidate then return end
        if candidate and id == candidate.owner then
            candidate = nil
        end
        if not held then return end

        if id == held.owner then
            local h = held
            held = nil
            h.endedVerified = true
            local k = choice_key(h.match, h.turn, h.choice)
            if h.reserved and h.selectVerified and not h.confirmedSent then
                h.confirmedSent = true
                executed_history[k] = { slot = h.targetSlot, glass = h.targetGlass }
                log("confirmed " .. k .. " slot=" .. tostring(h.targetSlot) .. " ended=true")
                publish_confirmed(h)
            elseif not h.reserved then
                not_executed_history[k] = true
                log("board expired on Fam K2_EndAbility: " .. k)
                publish_board_expired(h, "fam_ended_before_execute")
            else
                log("Fam ended after reserved without Select verification: " .. k)
            end
        elseif id == held.parent then
            local h = held
            held = nil
            local k = choice_key(h.match, h.turn, h.choice)
            if not h.reserved then
                not_executed_history[k] = true
                publish_board_expired(h, "parent_ended_before_execute")
            end
            log("parent ended: " .. k)
        end
    end)

    bind_key(Key.F5, function()
        if not steam_dll_loaded then
            init_steam_gateway()
        end
        if steam_fn_create_and_invite then
            log("F5 pressed -> Steam CreateLobby & ActivateGameOverlayInviteDialog")
            pcall(steam_fn_create_and_invite)
        else
            log("F5 pressed -> pukey_steam.dll not loaded")
        end
    end)

    bind_key(Key.F6, function()
        enable_bridge(nil, "f6")
    end)

    bind_key(Key.F8, function()
        disable_bridge("disabled_by_f8")
    end)

    init_steam_gateway()
    log("ready off (F5=Steam invite, F6=enable, F8=disable, role=" .. bridge_role .. ", ipc=" .. ipc_root .. ")")
end)

local function run_deferred_maintenance()
    if not enabled then return end
    if bridge_role == "host" then
        if equalized_game_id == nil then
            maybe_publish_host_board_state(last_choice_id)
        end
    else
        if pending_sync_status and not pending_sync_status_applied then
            try_apply_pending_sync_status()
        end
        if pending_sync_board and not pending_sync_board_applied then
            local ok, applied = pcall(apply_sync_board, pending_sync_board.cmd)
            pending_sync_board_applied = (ok and applied == true)
        end
    end
    reapply_locked_slots()
end

LoopAsync(POLL_INTERVAL_MS, function()
    pcall(poll_to_bridge)
    if steam_dll_loaded and steam_fn_tick then
        ExecuteInGameThread(function()
            pcall(steam_fn_tick)
        end)
    end
    if enabled then
        maintenance_tick_counter = maintenance_tick_counter + 1
        if maintenance_tick_counter >= 8 then
            maintenance_tick_counter = 0
            local need_maint = (next(pending_locked_slots) ~= nil)
                or (bridge_role == "host" and equalized_game_id == nil)
                or (bridge_role == "guest" and ((pending_sync_status ~= nil and not pending_sync_status_applied)
                    or (pending_sync_board ~= nil and not pending_sync_board_applied)))
            if need_maint then
                ExecuteInGameThread(function()
                    pcall(run_deferred_maintenance)
                end)
            end
        end
    end
    return false
end)
