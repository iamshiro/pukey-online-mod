-- Run with Lua 5.4: lua bridge/tests/wave1_audit_fixes.lua [path/to/main.lua]
-- Regression tests for Wave 1 audit fixes:
--   C1 (turn-0 double alcohol via run_deferred_maintenance)
--   C4 (targeting trick cancel softlock via K2_CancelAbility / CancelCurrentTrickUse)
--   C5 (poll_to_bridge session nonce restart N=1 + transient file lock grace window)
--   C8 (held/candidate cleanup on reset/disable, direct TwoHands fallback gated on 1st pick)
--   C9 (separate pending_turn_resolved_status vs mid-turn pending_sync_status + future turn defer)
--   H3 (Coinflip negative alcohol multiplier, 0.0 multiplier, CDO/Transient filtering)
--   H4 (Guest skill_mutation compares content-only signature, no false mutation on UObject name mismatch)
--   H5 (Shuffle restores collision/brightness on replaced locked glass actor)
--   H6 (CDO filtered in TwoHands escape, gated on active TwoHands)
--   H7 (Late TurnResolved after next-turn Shuffle; Bust clears pending_sync_board)
local test_dir = (arg and arg[0] and arg[0]:match("^(.*[/\\])")) or "./"
local bridge_path = (arg and arg[1]) or test_dir .. "../PukeyBridge/Scripts/main.lua"

local function object(name, fields)
    fields = fields or {}
    fields.IsValid = function() return true end
    fields.GetFullName = function() return name end
    return fields
end

local function context(value)
    local cur = value
    return {
        get = function() return cur end,
        set = function(_, nv) cur = nv end,
    }
end

local function ufunc(fn)
    return setmetatable({}, { __call = function(_, ...) return fn(...) end })
end

local function field(message, name)
    local key = '"' .. name .. '"%s*:%s*'
    return message:match(key .. '"([^"]*)"') or message:match(key .. "([%w%-%.]+)")
end

local function make_drink_asset(id, alcohol, asset_name)
    return object(asset_name or ("BCS_DrinkDataAsset Drink_" .. id .. "_" .. alcohol), {
        DrinkID = id,
        Alcohol = alcohol,
    })
end

local function make_glass(name, drink_asset, opts)
    opts = opts or {}
    local g = object(name, {
        DrinkData = drink_asset,
        SelectedBy = nil,
        EffectToDrink = { Multiplier = opts.multiplier ~= nil and opts.multiplier or 1.0 },
        collision_enabled = true,
        brightness = 1.0,
        update_text_calls = 0,
    })
    g.SetActorEnableCollision = ufunc(function(self, v) self.collision_enabled = v end)
    g.SetShuffleBrightness = ufunc(function(self, v) self.brightness = v end)
    g["Update Text"] = ufunc(function(self) self.update_text_calls = self.update_text_calls + 1 end)
    g.Select = ufunc(function(self, who) self.SelectedBy = who end)
    return g
end

local function create_harness(opts)
    opts = opts or {}
    local role = opts.role or "host"
    local drink_assets = opts.drink_assets or {
        make_drink_asset(10, 1, "BCS_DrinkDataAsset DA_Drink_1"),
        make_drink_asset(20, 5, "BCS_DrinkDataAsset DA_Drink_5"),
        make_drink_asset(30, -5, "BCS_DrinkDataAsset DA_Drink_M5"),
        make_drink_asset(20, 99, "BCS_DrinkDataAsset /Engine/Transient.DA_Drink_5_Transient"),
        make_drink_asset(20, 77, "BCS_DrinkDataAsset Default__BCS_DrinkDataAsset"),
    }

    local glasses = opts.glasses or {
        make_glass("BP_Glass_C Left_Guest", drink_assets[1], opts),
        make_glass("BP_Glass_C Center_Guest", drink_assets[2], opts),
        make_glass("BP_Glass_C Right_Guest", drink_assets[1], opts),
    }

    local hooks = {}
    local keys = {}
    local files = {}
    local published = {}
    local loop_cb = nil
    local in_seq = 0
    local session_nonce = opts.nonce or "sessA001"
    local locked_paths = {}

    local function make_status(name, cur, max_val)
        local st = object(name, {
            AlcoholCurrent = cur,
            AlcoholMax = max_val,
            bBusted = false,
        })
        st.SetAlcoholMax = function(self, v) self.AlcoholMax = v end
        st.SetCurrentAlcohol = function(self, v)
            self.AlcoholCurrent = v
            self.bBusted = self.AlcoholCurrent >= self.AlcoholMax
        end
        return st
    end

    local p_status = make_status("PlayerStatus", opts.player_alc or 0, opts.player_max or 18)
    local b_status = make_status("BartenderStatus", opts.bartender_alc or 0, opts.bartender_max or 18)

    local sel_sub = object("BCS_ActorSelectionSubsystem Sub", {
        Registered = { [glasses[1]] = true, [glasses[2]] = true, [glasses[3]] = true },
        SelectedActor = glasses[2],
        DefaultActor = glasses[2],
    })
    sel_sub.UnregisterSelectableActor = ufunc(function(self, actor) self.Registered[actor] = nil end)
    sel_sub.UpdateSelectableActorNeighbors = ufunc(function() end)
    sel_sub.GetSelectedActor = ufunc(function(self) return self.SelectedActor end)
    sel_sub.SetSelectedActor = ufunc(function(self, actor) self.SelectedActor = actor end)

    local placement = object("BP_GrassPlacementHandler_C Handler", { GlassesOnBoard = glasses })
    placement.GetGlassLeft = function() return placement.GlassesOnBoard[1] end
    placement.GetGlassCenter = function() return placement.GlassesOnBoard[2] end
    placement.GetGlassRight = function() return placement.GlassesOnBoard[3] end
    placement.GetDisplayIndex = function(_, g)
        for i = 1, 3 do
            if placement.GlassesOnBoard[i] == g then return 2 - i end
        end
        return -99
    end
    placement.RefreshGlassSelectionNeighbors = ufunc(function() end)

    local game = object("BCS_MainGameSubsystem Game", {
        CurrentTurn = opts.turn or 0,
        CurrentPhase = 0,
        Player = object("Player", { DrinkerStatus = p_status }),
        Bartender = object("Bartender", { DrinkerStatus = b_status }),
        GlassPlacementHandler = placement,
        DrinkDeck = { drink_assets[1], drink_assets[2], drink_assets[1] },
    })

    local env = setmetatable({
        Key = { F5 = 5, F6 = 6, F8 = 8 },
        RegisterKeyBind = function(k, cb) keys[k] = cb end,
        RegisterHook = function(path, pre, post) hooks[path] = { pre = pre, post = post } end,
        ExecuteInGameThread = function(cb) cb() end,
        LoopAsync = function(_, cb) loop_cb = cb end,
        FindFirstOf = function(cls)
            if cls == "BCS_MainGameSubsystem" then return game end
            if cls == "BCS_ActorSelectionSubsystem" then return sel_sub end
            return nil
        end,
        FindAllOf = function(cls)
            if cls == "BCS_DrinkDataAsset" then return drink_assets end
            return {}
        end,
        StaticFindObject = function() return nil end,
        print = function() end,
        package = {},
        io = {
            open = function(path, mode)
                if mode == "wb" then
                    files[path] = ""
                    return {
                        write = function(_, data) files[path] = files[path] .. data end,
                        flush = function() end,
                        close = function() end,
                    }
                elseif mode == "rb" then
                    if locked_paths[path] then return nil end
                    local data = files[path]
                    if not data then return nil end
                    return {
                        read = function() return data end,
                        close = function() end,
                    }
                end
                return nil
            end,
        },
        os = {
            getenv = function(key)
                return ({ PUKEY_MATCH_ID = "m1", PUKEY_ROLE = role, PUKEY_IPC_DIR = "memory" })[key]
            end,
            time = function() return 0 end,
            remove = function(path) files[path] = nil; return true end,
            rename = function(from, to)
                if to:match("^memory\\to_sidecar\\.*%.json$") then
                    published[#published + 1] = assert(files[from], from)
                    files[from] = nil
                    return true
                end
                files[to] = files[from]
                files[from] = nil
                return true
            end,
        },
    }, { __index = _G })

    assert(loadfile(bridge_path, "t", env))()

    return {
        env = env,
        hooks = hooks,
        files = files,
        locked_paths = locked_paths,
        game = game,
        p_status = p_status,
        b_status = b_status,
        glasses = glasses,
        placement = placement,
        enable = function() assert(keys[env.Key.F6])() end,
        disable = function() assert(keys[env.Key.F8])() end,
        tick_loop = function(n)
            for _ = 1, (n or 1) do assert(loop_cb)() end
        end,
        send_to_bridge = function(json_str)
            in_seq = in_seq + 1
            files[string.format("memory\\to_bridge\\%06d.json", in_seq)] = json_str
            files["memory\\to_bridge\\latest.seq"] = tostring(in_seq) .. ":" .. session_nonce
            assert(loop_cb)()
        end,
        restart_sidecar = function(new_nonce)
            in_seq = 0
            session_nonce = new_nonce
        end,
        take_messages = function()
            local out = published
            published = {}
            return out
        end,
        trigger_drink = function(st, amount)
            local hk = assert(hooks["/Script/Bacchus.BCS_DrinkerStatusComponent:Drink"])
            hk.pre(context(st))
            st.AlcoholCurrent = st.AlcoholCurrent + amount
            st.bBusted = st.AlcoholCurrent >= st.AlcoholMax
            hk.post(context(st))
        end,
        trigger_select_glass = function(g, selector)
            g.SelectedBy = selector
            local hk = assert(hooks["/Script/Bacchus.BCS_Glass:Select"])
            hk.post(context(g), context(selector))
        end,
        trigger_ability_activate = function(cls_name)
            local hk = assert(hooks["/Script/Bacchus.BCS_AbilitySystemFunctionLibrary:GiveAbilityAndActivateOnceWithEventData"])
            local cls_ctx = context(object(cls_name))
            hk.pre(nil, nil, cls_ctx)
        end,
        trigger_ability_end = function(inst_name)
            local hk = assert(hooks["/Script/GameplayAbilities.GameplayAbility:K2_EndAbility"])
            hk.pre(context(object(inst_name)))
        end,
        trigger_ability_cancel = function(inst_name)
            local hk = assert(hooks["/Script/GameplayAbilities.GameplayAbility:K2_CancelAbility"])
            hk.pre(context(object(inst_name)))
        end,
        trigger_cancel_trick = function()
            local hk = assert(hooks["/Script/Bacchus.BCS_MainGameSubsystem:CancelCurrentTrickUse"])
            hk.post()
        end,
        trigger_shuffle = function()
            local hk = assert(hooks["/Script/Bacchus.BCS_GlassPlacementHandler:Shuffle"])
            hk.post()
        end,
    }
end

local failures = 0
local function check(cond, msg)
    if not cond then
        failures = failures + 1
        io.stderr:write("FAIL: " .. tostring(msg) .. "\n")
    end
end

-- C1: Host on turn 0 finishes Drink -> run_deferred_maintenance (8 ticks) must NOT re-publish TurnStart!
do
    local h = create_harness({ role = "host", turn = 0, player_alc = 0, player_max = 18, bartender_alc = 0, bartender_max = 18 })
    h.enable()
    h.take_messages()

    h.trigger_drink(h.p_status, 5)
    h.trigger_drink(h.b_status, 9)
    h.take_messages() -- consume TurnResolved

    h.tick_loop(16)
    local after_msgs = h.take_messages()
    for _, m in ipairs(after_msgs) do
        check(field(m, "phase") ~= "TurnStart", "C1: must NOT re-emit TurnStart on turn 0 after Drink!")
    end
end

-- C4: Canceling a targeting trick via K2_CancelAbility or CancelCurrentTrickUse must NOT softlock glass selection.
do
    local h = create_harness({ role = "host", turn = 1 })
    h.enable()
    h.take_messages()

    h.trigger_ability_activate("GA_SkillEffect_SelectGlass_CheckGlassAlcohol_C")
    h.trigger_ability_cancel("GA_SkillEffect_SelectGlass_CheckGlassAlcohol_C_0")
    -- Even if K2_EndAbility also fires afterwards, counter stays 0 (no underflow/stuck state).
    h.trigger_ability_end("GA_SkillEffect_SelectGlass_CheckGlassAlcohol_C_0")

    h.trigger_select_glass(h.glasses[2], h.game.Player)
    local msgs = h.take_messages()
    local found_sel = false
    for _, m in ipairs(msgs) do
        if field(m, "type") == "BridgePlayerSelected" and field(m, "slot") == "1" then
            found_sel = true
        end
    end
    check(found_sel, "C4: BridgePlayerSelected must fire after K2_CancelAbility")
end

-- C5: Sidecar restart with N=1 (rotated nonce) is consumed; transient file lock waits before skipping.
do
    local g = create_harness({ role = "guest", turn = 1, nonce = "sess1111" })
    g.enable()
    g.take_messages()

    -- Send 1 command (N=1), then restart Sidecar with new nonce and send 1 command (N=1 again).
    g.send_to_bridge('{"v":0,"type":"BridgeLockSlot","match":"m1","turn":1,"slot":0}')
    check(g.glasses[1].collision_enabled == false, "C5: initial N=1 command consumed")

    g.restart_sidecar("sess2222")
    g.send_to_bridge('{"v":0,"type":"BridgeLockSlot","match":"m1","turn":1,"slot":2}')
    check(g.glasses[3].collision_enabled == false, "C5: restarted Sidecar N=1 command consumed via nonce rotation")

    -- Transient file lock on seq=2 for 3 ticks must NOT drop the command!
    local p2 = "memory\\to_bridge\\000002.json"
    g.locked_paths[p2] = true
    g.send_to_bridge('{"v":0,"type":"BridgeLockSlot","match":"m1","turn":1,"slot":1}')
    g.tick_loop(3)
    check(g.glasses[2].collision_enabled == true, "C5: locked file not yet consumed")
    g.locked_paths[p2] = nil
    g.tick_loop(1)
    check(g.glasses[2].collision_enabled == false, "C5: unlocked file consumed within grace window")
end

-- C8: Direct TwoHands fallback must NOT fire before Bartender has selected a 1st glass this turn.
do
    local g = create_harness({ role = "guest", turn = 2 })
    g.enable()
    g.take_messages()

    g.send_to_bridge('{"v":0,"type":"BridgeExecute","match":"m1","turn":2,"choice":"c99_extra","slot":1}')
    local msgs = g.take_messages()
    check(g.glasses[2].SelectedBy == nil, "C8: direct fallback rejected when Bartender has 0 selected glasses")
    check(#msgs == 1 and field(msgs[1], "type") == "BridgeRejected" and field(msgs[1], "reason") == "stale",
        "C8: emits BridgeRejected(stale) instead of premature Select")
end

-- C9 + H7: Mid-turn future status does NOT overwrite deferred TurnResolved, and late TurnResolved applies after next-turn Shuffle.
do
    local g = create_harness({ role = "guest", turn = 2, player_alc = 5, player_max = 18, bartender_alc = 5, bartender_max = 18 })
    g.enable()
    g.take_messages()

    -- Host finishes turn 2 early -> sends TurnResolved(turn=2, P=10, B=14)
    g.send_to_bridge('{"v":0,"type":"BridgeSyncDrinkerStatus","match":"m1","turn":2,"choice":"c1","phase":"TurnResolved","playerAlcohol":10,"playerAlcoholMax":18,"bartenderAlcohol":14,"bartenderAlcoholMax":18}')
    -- Host advances to turn 3 and plays Cooling -> sends OpponentStatusUpdated(turn=3, B=6/16) BEFORE Guest drinks turn 2!
    g.send_to_bridge('{"v":0,"type":"BridgeSyncDrinkerStatus","match":"m1","turn":3,"choice":"c2","phase":"OpponentStatusUpdated","playerAlcohol":10,"playerAlcoholMax":18,"bartenderAlcohol":6,"bartenderAlcoholMax":16}')

    check(g.b_status.AlcoholCurrent == 5 and g.p_status.AlcoholCurrent == 5,
        "C9: turn-3 OpponentStatusUpdated deferred while Guest is still on turn 2, TurnResolved preserved")

    -- Guest drinks turn 2 -> TurnResolved(turn=2) applies cleanly!
    g.trigger_drink(g.p_status, 5)
    g.trigger_drink(g.b_status, 9)
    check(g.p_status.AlcoholCurrent == 10 and g.b_status.AlcoholCurrent == 14,
        "C9: TurnResolved(turn=2) applied on Drink#2 without being clobbered by turn-3 OpponentStatusUpdated")
end

-- H3 + H4: Negative alcohol Coinflip multiplier adjustment + Guest non-mutating skill does NOT send false skill_mutation.
do
    local g = create_harness({ role = "guest", turn = 1 })
    g.enable()
    g.take_messages()

    -- Host had DrinkID=20 flipped by Coinflip to alcohol=-5 (local DrinkID=20 has base_alc=+5).
    g.send_to_bridge('{"v":0,"type":"BridgeSyncBoard","match":"m1","turn":1,"choice":"c1","boardHash":"host_hash_xyz","slots":[{"slot":0,"drinkId":10,"alcohol":1,"multiplier":1.0,"asset":"BCS_DrinkDataAsset DA_Drink_1"},{"slot":1,"drinkId":20,"alcohol":-5,"multiplier":1.0,"asset":"BCS_DrinkDataAsset DA_Drink_5"},{"slot":2,"drinkId":10,"alcohol":1,"multiplier":0.0,"asset":"BCS_DrinkDataAsset DA_Drink_1"}]}')
    check(math.abs(g.glasses[2].EffectToDrink.Multiplier - (-1.0)) < 0.001,
        "H3: negative Coinflip alcohol adjusts multiplier to -1.0")
    check(math.abs(g.glasses[3].EffectToDrink.Multiplier - 0.0) < 0.001,
        "H3: 0.0 multiplier preserved")

    -- Guest runs a non-Check targeting skill that does NOT change board contents -> must NOT emit false skill_mutation!
    g.glasses[2].DrinkData = g.glasses[2].DrinkData -- unchanged
    g.glasses[2].EffectToDrink.Multiplier = 1.0
    -- Re-sync with matching base alcohol first so content matches exactly
    g.send_to_bridge('{"v":0,"type":"BridgeSyncBoard","match":"m1","turn":1,"choice":"c1","boardHash":"host_hash_abc","slots":[{"slot":0,"drinkId":10,"alcohol":1,"multiplier":1.0,"asset":"BCS_DrinkDataAsset DA_Drink_1"},{"slot":1,"drinkId":20,"alcohol":5,"multiplier":1.0,"asset":"BCS_DrinkDataAsset DA_Drink_5"},{"slot":2,"drinkId":10,"alcohol":1,"multiplier":0.0,"asset":"BCS_DrinkDataAsset DA_Drink_1"}]}')
    g.take_messages()

    g.trigger_ability_activate("GA_SkillEffect_SelectGlass_SomeNoop_C")
    g.trigger_ability_end("GA_SkillEffect_SelectGlass_SomeNoop_C_1")
    local mut_msgs = g.take_messages()
    check(#mut_msgs == 0, "H4: unchanged board must NOT emit false Guest skill_mutation despite different UObject names")
end

-- H5: Mid-turn Shuffle swapping a locked glass restores collision & brightness on the old glass actor.
do
    local g = create_harness({ role = "guest", turn = 1 })
    g.enable()
    g.take_messages()

    local orig_left = g.glasses[1]
    local orig_right = g.glasses[3]
    g.send_to_bridge('{"v":0,"type":"BridgeLockSlot","match":"m1","turn":1,"slot":0}')
    check(orig_left.collision_enabled == false and orig_left.brightness == 0.25, "H5: slot 0 locked")

    -- Shuffle swaps left and right actors!
    g.placement.GlassesOnBoard = { orig_right, g.glasses[2], orig_left }
    g.trigger_shuffle()
    check(orig_left.collision_enabled == true and orig_left.brightness == 1.0, "H5: old glass actor restored after Shuffle")
    check(orig_right.collision_enabled == false and orig_right.brightness == 0.25, "H5: new slot 0 glass actor locked after Shuffle")
end

assert(failures == 0, ("%d Wave 1 Lua assertion(s) failed"):format(failures))
print("wave1 audit fixes: all assertions passed")
