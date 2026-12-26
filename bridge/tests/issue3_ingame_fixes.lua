-- Run with Lua 5.4: lua bridge/tests/issue3_ingame_fixes.lua [path/to/main.lua]
-- Regression tests for IAM-86 (Cooling pre-Drink sync), IAM-87 (keyboard slot lock),
-- IAM-88 (Hard Mode starting limits 18 vs 27), and IAM-89 (MultiplyAlcohol, DrinkBoard, Shuffle).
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
    -- Mimic UE4SS UFunction userdata where type(v) ~= "function" yet v(self, ...) is callable!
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
    local mult_store = { Multiplier = opts.multiplier or 1.0 }
    local g = object(name, {
        DrinkData = drink_asset,
        SelectedBy = nil,
        bIsFocusing = false,
        IsFocused = false,
        collision_enabled = true,
        brightness = 1.0,
        update_text_calls = 0,
    })
    if opts.copy_struct_semantics then
        -- Simulate UE4SS value-copy struct behavior where g.EffectToDrink.Multiplier = x writes to a copy,
        -- so bridge must fall back to g.EffectToDrink = { Multiplier = x }.
        setmetatable(g, {
            __index = function(_, k)
                if k == "EffectToDrink" then
                    return { Multiplier = mult_store.Multiplier }
                end
            end,
            __newindex = function(t, k, v)
                if k == "EffectToDrink" and type(v) == "table" and type(v.Multiplier) == "number" then
                    mult_store.Multiplier = v.Multiplier
                else
                    rawset(t, k, v)
                end
            end,
        })
    else
        g.EffectToDrink = mult_store
    end
    g.SetActorEnableCollision = ufunc(function(self, v) self.collision_enabled = v end)
    g.SetShuffleBrightness = ufunc(function(self, v) self.brightness = v end)
    g["Update Text"] = ufunc(function(self) self.update_text_calls = self.update_text_calls + 1 end)
    g.get_multiplier = function() return mult_store.Multiplier end
    return g
end

local function create_harness(opts)
    opts = opts or {}
    local role = opts.role or "host"
    local drink_assets = opts.drink_assets or {
        make_drink_asset(10, 1, "BCS_DrinkDataAsset DA_Drink_1"),
        make_drink_asset(20, 5, "BCS_DrinkDataAsset DA_Drink_5"),
        make_drink_asset(30, -3, "BCS_DrinkDataAsset DA_Drink_M3"),
        make_drink_asset(40, 9, "BCS_DrinkDataAsset DA_Drink_9"),
        make_drink_asset(90, 5, "BCS_DrinkDataAsset DA_Drink_5B"),
    }

    local glasses = opts.glasses or {
        make_glass("BP_Glass_C Left", drink_assets[2], opts),
        make_glass("BP_Glass_C Center", drink_assets[2], opts),
        make_glass("BP_Glass_C Right", drink_assets[1], opts),
    }

    local hooks = {}
    local keys = {}
    local files = {}
    local published = {}
    local loop_cb = nil
    local in_seq = 0

    local function make_status(name, cur, max_val)
        local st = object(name, {
            AlcoholCurrent = cur,
            AlcoholMax = max_val,
            bBusted = false,
            set_max_calls = {},
            set_cur_calls = {},
        })
        st.SetAlcoholMax = function(self, v)
            self.set_max_calls[#self.set_max_calls + 1] = v
            self.AlcoholMax = v
            local h = hooks["/Script/Bacchus.BCS_DrinkerStatusComponent:SetAlcoholMax"]
            if h and h.post then h.post(context(self), context(v)) end
        end
        st.SetCurrentAlcohol = function(self, v, show)
            self.set_cur_calls[#self.set_cur_calls + 1] = v
            self.AlcoholCurrent = v
            self.bBusted = self.AlcoholCurrent >= self.AlcoholMax
        end
        return st
    end

    local p_status = make_status("PlayerStatus", opts.player_alc or 0, opts.player_max or 18)
    local b_status = make_status("BartenderStatus", opts.bartender_alc or 0, opts.bartender_max or 18)

    local sel_sub = object("BCS_ActorSelectionSubsystem Sub", {
        Registered = { [glasses[1]] = true, [glasses[2]] = true, [glasses[3]] = true },
        Neighbors = {},
        SelectedActor = glasses[2],
        DefaultActor = glasses[2],
        unregistered_log = {},
    })
    sel_sub.UnregisterSelectableActor = ufunc(function(self, actor)
        self.Registered[actor] = nil
        self.unregistered_log[#self.unregistered_log + 1] = actor:GetFullName()
    end)
    sel_sub.UpdateSelectableActorNeighbors = ufunc(function(self, actor, nb)
        self.Neighbors[actor] = nb
    end)
    sel_sub.GetSelectedActor = ufunc(function(self)
        return self.SelectedActor
    end)
    sel_sub.SetSelectedActor = ufunc(function(self, actor)
        self.SelectedActor = actor
        local h = hooks["/Script/Bacchus.BCS_ActorSelectionSubsystem:SetSelectedActor"]
        if h and h.post then h.post(context(self), context(actor)) end
    end)
    sel_sub.SetSelectionEnabled = ufunc(function(self, enabled_flag)
        local h = hooks["/Script/Bacchus.BCS_ActorSelectionSubsystem:SetSelectionEnabled"]
        if h and h.post then h.post(context(self), context(enabled_flag)) end
    end)

    local placement = object("BP_GrassPlacementHandler_C Handler", {
        GlassesOnBoard = glasses,
        refresh_neighbors_calls = 0,
    })
    placement.GetGlassLeft = function() return placement.GlassesOnBoard[1] end
    placement.GetGlassCenter = function() return placement.GlassesOnBoard[2] end
    placement.GetGlassRight = function() return placement.GlassesOnBoard[3] end
    placement.GetDisplayIndex = function(_, g)
        for i = 1, 3 do
            if placement.GlassesOnBoard[i] == g then return 2 - i end
        end
        return -99
    end
    placement.RefreshGlassSelectionNeighbors = ufunc(function(self)
        self.refresh_neighbors_calls = self.refresh_neighbors_calls + 1
        for i = 1, #self.GlassesOnBoard do
            sel_sub.Registered[self.GlassesOnBoard[i]] = true
        end
        sel_sub.DefaultActor = self.GlassesOnBoard[2]
        local h = hooks["/Script/Bacchus.BCS_GlassPlacementHandler:RefreshGlassSelectionNeighbors"]
        if h and h.post then h.post(context(self)) end
    end)

    local bottles = {}
    local placed_bottles = {}
    for i = 1, 3 do
        local b = object("BP_Drink_C Bottle_" .. i, {
            DrinkData = drink_assets[4],
            ucs_calls = 0,
            update_num_calls = 0,
        })
        b.UserConstructionScript = ufunc(function(self) self.ucs_calls = self.ucs_calls + 1 end)
        b.UpdateNumber = ufunc(function(self) self.update_num_calls = self.update_num_calls + 1 end)
        bottles[i] = b

        local pb = object("BP_Drink_C PlacedBottle_" .. i, {
            DrinkData = drink_assets[1],
            ucs_calls = 0,
            update_num_calls = 0,
        })
        pb.UserConstructionScript = ufunc(function(self) self.ucs_calls = self.ucs_calls + 1 end)
        pb.UpdateNumber = ufunc(function(self) self.update_num_calls = self.update_num_calls + 1 end)
        placed_bottles[i] = pb
    end
    local drink_board = object("BP_DrinkBoard_C DrinkBoard", {
        ["Drink Options"] = { drink_assets[4], drink_assets[4], drink_assets[4] },
        ["Spawned Drinks"] = bottles,
    })
    local drink_placement = object("BP_DrinkPlacementHandler_C DrinkPlacement", {
        PlacedDrinks = placed_bottles,
    })

    local twice_abilities = {}
    local bartender_state_cls = object("GA_MainGameState_SelectGlassBartender_C")

    local game = object("BCS_MainGameSubsystem Game", {
        CurrentTurn = opts.turn or 0,
        CurrentPhase = 0,
        Player = object("Player", { DrinkerStatus = p_status }),
        Bartender = object("Bartender", { DrinkerStatus = b_status }),
        GlassPlacementHandler = placement,
        DrinkPlacementHandler = drink_placement,
        DrinkDeck = { drink_assets[4], drink_assets[4], drink_assets[4] },
    })
    game.GetSortedDrinks = function(_, arr)
        local copy = {}
        for i = 1, #arr do copy[i] = arr[i] end
        table.sort(copy, function(a, b)
            if a.Alcohol ~= b.Alcohol then return a.Alcohol < b.Alcohol end
            return a.DrinkID < b.DrinkID
        end)
        return copy
    end

    local env = setmetatable({
        Key = { F5 = 5, F6 = 6, F8 = 8 },
        RegisterKeyBind = function(k, cb) keys[k] = cb end,
        RegisterHook = function(path, pre, post) hooks[path] = { pre = pre, post = post } end,
        ExecuteInGameThread = function(cb) cb() end,
        LoopAsync = function(_, cb) loop_cb = cb end,
        FindFirstOf = function(cls)
            if cls == "BCS_MainGameSubsystem" then return game end
            if cls == "BCS_ActorSelectionSubsystem" then return sel_sub end
            if cls == "BP_DrinkBoard_C" then return drink_board end
            if cls == "BP_DrinkPlacementHandler_C" then return drink_placement end
            return nil
        end,
        FindAllOf = function(cls)
            if cls == "BCS_DrinkDataAsset" then return drink_assets end
            if cls == "GA_SkillEffect_SelectGlassTwice_C" then return twice_abilities end
            return {}
        end,
        StaticFindObject = function(path)
            if path:find("GA_MainGameState_SelectGlassBartender_C", 1, true) then
                return bartender_state_cls
            end
            return nil
        end,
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

    local h = {
        env = env,
        hooks = hooks,
        keys = keys,
        game = game,
        p_status = p_status,
        b_status = b_status,
        glasses = glasses,
        placement = placement,
        sel_sub = sel_sub,
        drink_board = drink_board,
        drink_placement = drink_placement,
        bottles = bottles,
        placed_bottles = placed_bottles,
        twice_abilities = twice_abilities,
        bartender_state_cls = bartender_state_cls,
        drink_assets = drink_assets,
        enable = function()
            assert(keys[env.Key.F6])()
        end,
        disable = function()
            assert(keys[env.Key.F8])()
        end,
        send_to_bridge = function(json_str)
            in_seq = in_seq + 1
            files[string.format("memory\\to_bridge\\%06d.json", in_seq)] = json_str
            files["memory\\to_bridge\\latest.seq"] = tostring(in_seq)
            assert(loop_cb)()
        end,
        take_messages = function()
            local out = published
            published = {}
            return out
        end,
        trigger_add_current_alcohol = function(st, delta)
            st.AlcoholCurrent = st.AlcoholCurrent + delta
            local hk = assert(hooks["/Script/Bacchus.BCS_DrinkerStatusComponent:AddCurrentAlcohol"])
            hk.post(context(st), context(delta))
        end,
        trigger_add_alcohol_max = function(st, delta)
            st.AlcoholMax = st.AlcoholMax + delta
            local hk = assert(hooks["/Script/Bacchus.BCS_DrinkerStatusComponent:AddAlcoholMax"])
            hk.post(context(st), context(delta))
        end,
        trigger_drink = function(st, amount)
            local hk = assert(hooks["/Script/Bacchus.BCS_DrinkerStatusComponent:Drink"])
            hk.pre(context(st))
            -- Even if Drink internally invokes AddCurrentAlcohol, it must NOT emit BridgePlayerStatusChanged.
            st.AlcoholCurrent = st.AlcoholCurrent + amount
            local add_hk = hooks["/Script/Bacchus.BCS_DrinkerStatusComponent:AddCurrentAlcohol"]
            if add_hk and add_hk.post then add_hk.post(context(st), context(amount)) end
            st.bBusted = st.AlcoholCurrent >= st.AlcoholMax
            hk.post(context(st))
        end,
        trigger_ability_activate = function(cls_name)
            local hk = assert(hooks["/Script/Bacchus.BCS_AbilitySystemFunctionLibrary:GiveAbilityAndActivateOnceWithEventData"])
            local cls_ctx = context(object(cls_name))
            hk.pre(nil, nil, cls_ctx)
            return cls_ctx:get()
        end,
        trigger_reset = function()
            local hk = assert(hooks["/Script/Bacchus.BCS_MainGameSubsystem:Reset"])
            hk.post()
        end,
        trigger_setup_drink_deck = function()
            local hk = assert(hooks["/Script/Bacchus.BCS_MainGameSubsystem:SetupDrinkDeck"])
            hk.post()
        end,
        trigger_drink_board_show = function()
            local hk = assert(hooks["/Game/Bacchus/Gameplay/Prop/DrinkBoard/BP_DrinkBoard.BP_DrinkBoard_C:Show"])
            assert(hk.post or hk.pre)()
        end,
        trigger_drink_place = function()
            local hk = assert(hooks["/Script/Bacchus.BCS_DrinkPlacementHandler:Place"])
            hk.post()
        end,
        trigger_ability_end = function(inst_name)
            local hk = assert(hooks["/Script/GameplayAbilities.GameplayAbility:K2_EndAbility"])
            hk.pre(context(object(inst_name)))
        end,
        trigger_open_to_player = function(g)
            local hk = assert(hooks["/Script/Bacchus.BCS_Glass:OpenToPlayer"])
            hk.pre(context(g))
            hk.post(context(g))
        end,
        trigger_take_selected = function()
            local hk = assert(hooks["/Script/Bacchus.BCS_GlassPlacementHandler:TakeSelectedGlass"])
            hk.pre()
        end,
        trigger_add_glass = function()
            local hk = assert(hooks["/Script/Bacchus.BCS_GlassPlacementHandler:AddGlassToBoard"])
            hk.post()
        end,
        trigger_shuffle = function()
            local hk = assert(hooks["/Script/Bacchus.BCS_GlassPlacementHandler:Shuffle"])
            hk.post()
        end,
        trigger_open_status_check = function()
            local hk = assert(hooks["/Script/Bacchus.BCS_StatusCheckSubsystem:OpenStatusCheck"])
            hk.pre()
        end,
    }
    return h
end

local failures = 0
local function check(cond, msg)
    if not cond then
        failures = failures + 1
        io.stderr:write("FAIL: " .. tostring(msg) .. "\n")
    end
end

-- =========================================================================
-- IAM-86: Cooling pre-Drink status sync & no premature TurnResolved max sync
-- =========================================================================
do
    -- 1) Host applies Cooling (-8 current, -2 max): emits BridgePlayerStatusChanged twice (not BridgePerkApplied).
    local h = create_harness({ role = "host", turn = 6, player_alc = 14, player_max = 18, bartender_alc = 14, bartender_max = 18 })
    h.enable()
    h.take_messages()

    h.trigger_add_current_alcohol(h.p_status, -8)
    h.trigger_add_alcohol_max(h.p_status, -2)

    local msgs = h.take_messages()
    check(#msgs == 2, "IAM-86 host cooling: expected 2 status messages, got " .. #msgs)
    check(field(msgs[1], "type") == "BridgePlayerStatusChanged", "IAM-86 msg1 type")
    check(field(msgs[1], "alcoholCurrent") == "6" and field(msgs[1], "alcoholDelta") == "-8", "IAM-86 msg1 values")
    check(field(msgs[2], "type") == "BridgePlayerStatusChanged", "IAM-86 msg2 type")
    check(field(msgs[2], "alcoholCurrent") == "6" and field(msgs[2], "alcoholMax") == "16" and field(msgs[2], "alcoholMaxDelta") == "-2", "IAM-86 msg2 values")

    -- Drink must NOT emit BridgePlayerStatusChanged even if AddCurrentAlcohol fires inside Drink.
    h.trigger_drink(h.p_status, 5)
    h.trigger_drink(h.b_status, 9)
    local drink_msgs = h.take_messages()
    check(#drink_msgs == 1 and field(drink_msgs[1], "type") == "BridgeTurnResolved", "IAM-86 Drink must not emit BridgePlayerStatusChanged")
end

do
    -- 2) Guest receives OpponentStatusUpdated (Host cooled 14/18 -> 6/16) BEFORE Drink,
    --    while Guest's own Player is 14/18 (or cooled to 10/16 locally) -> ONLY Bartender updated!
    local g = create_harness({ role = "guest", turn = 6, player_alc = 14, player_max = 18, bartender_alc = 14, bartender_max = 18 })
    g.enable()
    g.take_messages()

    g.send_to_bridge('{"v":0,"type":"BridgeSyncDrinkerStatus","match":"m1","turn":6,"choice":"c1","phase":"OpponentStatusUpdated","playerAlcohol":14,"playerAlcoholMax":18,"bartenderAlcohol":6,"bartenderAlcoholMax":16}')
    check(g.b_status.AlcoholCurrent == 6 and g.b_status.AlcoholMax == 16, "IAM-86 guest Bartender updated to 6/16 before Drink")
    check(g.p_status.AlcoholCurrent == 14 and g.p_status.AlcoholMax == 18, "IAM-86 guest Player untouched by OpponentStatusUpdated")

    -- Now Host Drink finishes early and sends TurnResolved BEFORE Guest drinks: must NOT overwrite current or max yet!
    g.send_to_bridge('{"v":0,"type":"BridgeSyncDrinkerStatus","match":"m1","turn":6,"choice":"c1","phase":"TurnResolved","playerAlcohol":23,"playerAlcoholMax":18,"bartenderAlcohol":11,"bartenderAlcoholMax":16}')
    check(g.b_status.AlcoholCurrent == 6 and g.p_status.AlcoholCurrent == 14, "IAM-86 TurnResolved deferred until Guest Drink#2")

    -- Guest runs Drink#1 (Bartender +5 -> 11/16, NOT busted!) and Drink#2 (Player +9 -> 23/18, busted!).
    g.trigger_drink(g.b_status, 5)
    check(g.b_status.AlcoholCurrent == 11 and g.b_status.bBusted == false, "IAM-86 Guest Bartender 6+5=11/16 NOT busted")
    g.trigger_drink(g.p_status, 9)
    check(g.p_status.AlcoholCurrent == 23 and g.p_status.bBusted == true, "IAM-86 Guest Player 14+9=23/18 busted")
    local resolved = g.take_messages()
    check(#resolved == 1 and field(resolved[1], "playerBusted") == "true" and field(resolved[1], "bartenderBusted") == "false",
        "IAM-86 Guest resolves WinnerA (playerBusted=true, bartenderBusted=false), NOT Draw")
end

do
    -- 3) Host receives OpponentStatusUpdated (Guest cooled 11/17 -> 3/15) before Drink, then Host drinks:
    --    Host's Drink#2 must NOT revert scores back to pre-Drink 3/15!
    local h = create_harness({ role = "host", turn = 3, player_alc = 12, player_max = 17, bartender_alc = 11, bartender_max = 17 })
    h.enable()
    h.take_messages()

    h.send_to_bridge('{"v":0,"type":"BridgeSyncDrinkerStatus","match":"m1","turn":3,"choice":"c1","phase":"OpponentStatusUpdated","playerAlcohol":12,"playerAlcoholMax":17,"bartenderAlcohol":3,"bartenderAlcoholMax":15}')
    check(h.b_status.AlcoholCurrent == 3 and h.b_status.AlcoholMax == 15, "IAM-86 host Bartender updated to 3/15 before Drink")

    h.trigger_drink(h.p_status, 5)
    h.trigger_drink(h.b_status, 14)
    check(h.p_status.AlcoholCurrent == 17 and h.b_status.AlcoholCurrent == 17 and h.b_status.AlcoholMax == 15,
        "IAM-86 host post-Drink scores 17/17 and 17/15 preserved")
end

-- =========================================================================
-- IAM-87: Keyboard selection blocked for opponent-locked glass
-- =========================================================================
do
    local g = create_harness({ role = "guest", turn = 0 })
    g.enable()
    g.take_messages()

    -- Lock Center (slot 1), which is initially SelectedActor and DefaultActor.
    g.send_to_bridge('{"v":0,"type":"BridgeLockSlot","match":"m1","turn":0,"slot":1}')

    local left, center, right = g.glasses[1], g.glasses[2], g.glasses[3]
    check(center.collision_enabled == false and center.brightness == 0.25, "IAM-87 center collision disabled & dimmed")
    check(g.sel_sub.Registered[center] == nil, "IAM-87 center unregistered from BCS_ActorSelectionSubsystem")
    check(g.sel_sub.SelectedActor == left, "IAM-87 keyboard focus moved from locked center to free left glass")
    check(g.sel_sub.DefaultActor == left, "IAM-87 DefaultActor moved off locked center")
    check(g.sel_sub.Neighbors[left] and g.sel_sub.Neighbors[left].Right == right, "IAM-87 left neighbor wired directly to right")
    check(g.sel_sub.Neighbors[right] and g.sel_sub.Neighbors[right].Left == left, "IAM-87 right neighbor wired directly to left")

    -- Game calls RefreshGlassSelectionNeighbors & SetSelectionEnabled(true) & SetSelectedActor(center):
    -- bridge must keep center unregistered and redirect focus away from center!
    g.placement:RefreshGlassSelectionNeighbors()
    g.sel_sub:SetSelectionEnabled(true)
    g.sel_sub:SetSelectedActor(center)
    check(g.sel_sub.Registered[center] == nil, "IAM-87 center stays unregistered after RefreshGlassSelectionNeighbors")
    check(g.sel_sub.SelectedActor == left, "IAM-87 SetSelectedActor(center) redirected back to free glass")

    -- Skill effect temporarily unlocks glasses for targeting, then K2_EndAbility re-locks slot 1!
    g.trigger_ability_activate("GA_SkillEffect_SelectGlass_CheckGlassAlcohol_C")
    check(center.collision_enabled == true and g.sel_sub.Registered[center] == true, "IAM-87 skill temporarily restores center for targeting")
    g.trigger_ability_end("GA_SkillEffect_SelectGlass_CheckGlassAlcohol_C_1")
    check(center.collision_enabled == false and g.sel_sub.Registered[center] == nil, "IAM-87 center re-locked after skill ends")

    -- Drink#2 unlocks all slots and restores selection neighbors.
    g.trigger_drink(g.p_status, 1)
    g.trigger_drink(g.b_status, 1)
    check(center.collision_enabled == true and center.brightness == 1.0 and g.sel_sub.Registered[center] == true,
        "IAM-87 center unlocked after Drink#2")
end

-- =========================================================================
-- IAM-88: Hard Mode starting limits (18 vs 27) auto-equalized without F8->F6
-- =========================================================================
do
    -- Host enabled before GA_MainGameState_Start_C sets Bartender AlcoholMax=27.
    local h = create_harness({ role = "host", turn = 0, player_alc = 0, player_max = 18, bartender_alc = 0, bartender_max = 18 })
    h.enable()
    h.take_messages()

    -- Game runs Start ability with stale alcohol=6 from previous match and sets Hard Mode Fam max = 27!
    h.p_status.AlcoholCurrent = 6
    h.trigger_ability_activate("GA_MainGameState_Start_C")
    h.b_status:SetAlcoholMax(27)
    check(h.b_status.AlcoholMax == 18, "IAM-88 host Bartender immediately re-equalized from 27 -> 18")
    local max_msgs = h.take_messages()
    check(#max_msgs >= 1 and field(max_msgs[#max_msgs], "phase") == "PerkUpdated" and field(max_msgs[#max_msgs], "bartenderAlcoholMax") == "18",
        "IAM-88 SetAlcoholMax emits PerkUpdated (limit-only, does not leak stale alcohol=6 as TurnStart)")

    -- Now Start clears alcohol to 0 and calls Reset(): MUST publish clean TurnStart A=0/18 B=0/18!
    h.p_status.AlcoholCurrent = 0
    h.b_status.AlcoholCurrent = 0
    h.trigger_reset()
    local start_msgs = h.take_messages()
    check(#start_msgs >= 1 and field(start_msgs[#start_msgs], "phase") == "TurnStart" and field(start_msgs[#start_msgs], "playerAlcohol") == "0" and field(start_msgs[#start_msgs], "bartenderAlcoholMax") == "18",
        "IAM-88 Reset publishes clean TurnStart A=0/18 B=0/18")

    -- When GA_MainGameState_Start_C ends, limits stay 18/18.
    h.trigger_ability_end("GA_MainGameState_Start_C_0")
    check(h.b_status.AlcoholMax == 18, "IAM-88 host Bartender stays 18 after Start K2_EndAbility")
end

do
    -- Guest receives TurnStart(18/18) BEFORE Guest's GA_MainGameState_Start_C runs (even with different local save 16/27):
    -- Start must preserve Host's TurnStart(18/18) and keep both limits equalized to 18!
    local g = create_harness({ role = "guest", turn = 0, player_alc = 0, player_max = 16, bartender_alc = 0, bartender_max = 27 })
    g.enable()
    g.send_to_bridge('{"v":0,"type":"BridgeSyncDrinkerStatus","match":"m1","turn":0,"choice":"c1","phase":"TurnStart","playerAlcohol":0,"playerAlcoholMax":18,"bartenderAlcohol":0,"bartenderAlcoholMax":18}')
    g.trigger_ability_activate("GA_MainGameState_Start_C")
    g.p_status:SetAlcoholMax(16)
    g.b_status:SetAlcoholMax(27)
    check(g.b_status.AlcoholMax == 18, "IAM-88 guest Bartender reverted from 27 -> 18 on SetAlcoholMax during Start")
    g.trigger_ability_end("GA_MainGameState_Start_C_0")
    check(g.p_status.AlcoholMax == 18 and g.b_status.AlcoholMax == 18, "IAM-88 guest preserves Host 18/18 after Start K2_EndAbility")
end

-- =========================================================================
-- IAM-89: MultiplyAlcohol, StatusCheck BP_DrinkBoard_C, and Shuffle sync
-- =========================================================================
do
    -- 1) Guest receives BridgeSyncBoard(turn=2, [1, 1, 5]) -> updates glasses, Update Text, AND BP_DrinkBoard_C bottles [1, 1, 5]!
    local g = create_harness({ role = "guest", turn = 2, copy_struct_semantics = true })
    g.enable()
    g.take_messages()

    g.send_to_bridge('{"v":0,"type":"BridgeSyncBoard","match":"m1","turn":2,"choice":"c1","boardHash":"h_t2","slots":[{"slot":0,"drinkId":10,"alcohol":1,"multiplier":1.0,"asset":"BCS_DrinkDataAsset DA_Drink_1"},{"slot":1,"drinkId":90,"alcohol":5,"multiplier":1.0,"asset":"BCS_DrinkDataAsset DA_Drink_5B"},{"slot":2,"drinkId":10,"alcohol":1,"multiplier":1.0,"asset":"BCS_DrinkDataAsset DA_Drink_1"}]}')

    check(g.glasses[1].DrinkData.Alcohol == 1 and g.glasses[2].DrinkData.Alcohol == 5 and g.glasses[3].DrinkData.Alcohol == 1,
        "IAM-89 guest glasses synced to 1/5/1")
    check(g.glasses[1].update_text_calls >= 1 and g.glasses[2].update_text_calls >= 1,
        "IAM-89 Update Text called on synced glasses")
    -- BP_DrinkBoard_C bottles must be sorted: 1, 1, 5!
    check(g.bottles[1].DrinkData.Alcohol == 1 and g.bottles[2].DrinkData.Alcohol == 1 and g.bottles[3].DrinkData.Alcohol == 5,
        "IAM-89 BP_DrinkBoard_C bottles synced to sorted 1/1/5")
    check(g.bottles[1].ucs_calls >= 1 and g.bottles[1].update_num_calls >= 1,
        "IAM-89 BP_Drink_C UserConstructionScript & UpdateNumber called")

    -- Opening Status Check does NOT spam UserConstructionScript when DrinkData already matches,
    -- but re-syncs if a bottle drifted back to a wrong drink!
    local prev_ucs = g.bottles[1].ucs_calls
    g.trigger_open_status_check()
    check(g.bottles[1].ucs_calls == prev_ucs, "M2: OpenStatusCheck skips UserConstructionScript when bottle already matches")
    g.bottles[1].DrinkData = g.drink_assets[4]
    g.trigger_open_status_check()
    check(g.bottles[1].DrinkData.Alcohol == 1 and g.bottles[1].ucs_calls == prev_ucs + 1, "IAM-89 OpenStatusCheck refreshes drifted BP_DrinkBoard_C bottle")

    -- 2) Guest activates MultiplyAlcohol on slot 1 (5x1 -> 5x2):
    --    OpenToPlayer & TakeSelectedGlass must NOT wipe multiplier back to 1.0,
    --    and K2_EndAbility publishes BridgeBoardState(reason="skill_mutation") with multiplier=2.0000!
    g.trigger_ability_activate("GA_SkillEffect_SelectGlass_MultiplyAlcohol_C")
    g.glasses[2].EffectToDrink = { Multiplier = 2.0 }
    g.trigger_open_to_player(g.glasses[2])
    check(math.abs(g.glasses[2].get_multiplier() - 2.0) < 0.001,
        "IAM-89 OpenToPlayer during MultiplyAlcohol did NOT reset multiplier back to 1.0")
    g.trigger_ability_end("GA_SkillEffect_SelectGlass_MultiplyAlcohol_C_1")

    local mut_msgs = g.take_messages()
    check(#mut_msgs == 1, "IAM-89 Guest MultiplyAlcohol published 1 BridgeBoardState, got " .. #mut_msgs)
    check(mut_msgs[1] and field(mut_msgs[1], "type") == "BridgeBoardState", "IAM-89 Guest mutation type")
    check(mut_msgs[1] and field(mut_msgs[1], "reason") == "skill_mutation", "IAM-89 Guest mutation reason=skill_mutation")
    check(mut_msgs[1] and mut_msgs[1]:find('"slot":1,"drinkId":90,"alcohol":5,"multiplier":2.0000', 1, true) ~= nil,
        "IAM-89 Guest mutation payload has slot 1 multiplier=2.0000")

    g.trigger_take_selected()
    check(math.abs(g.glasses[2].get_multiplier() - 2.0) < 0.001,
        "IAM-89 TakeSelectedGlass did NOT reset multiplier back to 1.0")

    -- 3) Next turn (turn=3): Shuffle runs on Guest BEFORE turn=3 BridgeSyncBoard arrives ->
    --    must NOT re-apply turn=2's stale board!
    g.game.CurrentTurn = 3
    g.glasses[1].DrinkData = g.drink_assets[3] -- -3
    g.glasses[2].DrinkData = g.drink_assets[4] -- +9
    g.glasses[3].DrinkData = g.drink_assets[2] -- +5
    g.trigger_shuffle()
    check(g.glasses[2].DrinkData.Alcohol == 9, "IAM-89 Shuffle on turn 3 did NOT re-apply stale turn 2 board")

    -- Turn 4 BridgeSyncBoard arrives early while Guest is still on turn 3 -> deferred until turn 4!
    g.send_to_bridge('{"v":0,"type":"BridgeSyncBoard","match":"m1","turn":4,"choice":"c5","boardHash":"h_t4","slots":[{"slot":0,"drinkId":30,"alcohol":-3,"multiplier":1.0,"asset":"BCS_DrinkDataAsset DA_Drink_M3"},{"slot":1,"drinkId":30,"alcohol":-3,"multiplier":1.0,"asset":"BCS_DrinkDataAsset DA_Drink_M3"},{"slot":2,"drinkId":20,"alcohol":5,"multiplier":1.0,"asset":"BCS_DrinkDataAsset DA_Drink_5"}]}')
    check(g.glasses[2].DrinkData.Alcohol == 9, "IAM-89 future turn=4 sync deferred while CurrentTurn=3")
    g.game.CurrentTurn = 4
    g.trigger_add_glass()
    check(g.glasses[1].DrinkData.Alcohol == -3 and g.glasses[2].DrinkData.Alcohol == -3 and g.glasses[3].DrinkData.Alcohol == 5,
        "IAM-89 deferred turn=4 sync applied immediately on AddGlassToBoard when CurrentTurn=4")
end

do
    -- 4) Host receives Guest's BridgeSyncBoard(multiplier=2.0) with copy-struct semantics -> applies 2.0 and does not loop!
    local h = create_harness({ role = "host", turn = 5, copy_struct_semantics = true })
    h.enable()
    h.take_messages()

    h.send_to_bridge('{"v":0,"type":"BridgeSyncBoard","match":"m1","turn":5,"choice":"c1","boardHash":"h_mut","slots":[{"slot":0,"drinkId":20,"alcohol":5,"multiplier":1.0,"asset":"BCS_DrinkDataAsset DA_Drink_5"},{"slot":1,"drinkId":20,"alcohol":5,"multiplier":2.0,"asset":"BCS_DrinkDataAsset DA_Drink_5"},{"slot":2,"drinkId":10,"alcohol":1,"multiplier":1.0,"asset":"BCS_DrinkDataAsset DA_Drink_1"}]}')
    check(math.abs(h.glasses[2].get_multiplier() - 2.0) < 0.001, "IAM-89 host applied Guest multiplier=2.0 (copy-struct fallback)")
    check(h.glasses[2].update_text_calls >= 1, "IAM-89 host refreshed glass Update Text")

    -- Host AddGlassToBoard emits reason="placed", and Shuffle emits reason="shuffle" when board changes.
    h.game.CurrentTurn = 6
    h.trigger_add_glass()
    local placed_msgs = h.take_messages()
    check(#placed_msgs == 1 and field(placed_msgs[1], "reason") == "placed", "IAM-89 host AddGlassToBoard emits reason=placed")
    -- Permute glasses during Shuffle so boardHash changes
    h.glasses[1], h.glasses[3] = h.glasses[3], h.glasses[1]
    h.placement.GlassesOnBoard = h.glasses
    h.trigger_shuffle()
    local shuf_msgs = h.take_messages()
    check(#shuf_msgs == 1 and field(shuf_msgs[1], "reason") == "shuffle", "IAM-89 host Shuffle emits reason=shuffle")
end

-- =========================================================================
-- PlayDrinkToBoard early deck sync (no 3x1 bottles) & TwoHands 0-free redirect
-- =========================================================================
do
    -- 1) Host rolls [1, 5, 5] in SetupDrinkDeck BEFORE glasses are placed -> emits reason="deck"
    local h = create_harness({ role = "host", turn = 1 })
    h.game.DrinkDeck = { h.drink_assets[1], h.drink_assets[2], h.drink_assets[2] }
    h.placement.GlassesOnBoard = {} -- no glasses poured yet during PlayDrinkToBoard
    h.enable()
    h.take_messages()

    h.trigger_setup_drink_deck()
    local deck_msgs = h.take_messages()
    check(#deck_msgs == 1 and field(deck_msgs[1], "type") == "BridgeBoardState" and field(deck_msgs[1], "reason") == "deck",
        "PlayDrinkToBoard host SetupDrinkDeck publishes BridgeBoardState(reason=deck)")

    -- 2) Guest is in PlayDrinkToBoard (0 glasses on board, local RNG rolled [1,1,1] bottles!)
    --    Receives BridgeSyncBoard([1, 5, 5]) -> MUST immediately update DrinkDeck, BP_DrinkBoard_C, and PlacedDrinks to [1, 5, 5]!
    local g = create_harness({ role = "guest", turn = 1 })
    g.placement.GlassesOnBoard = {}
    g.game.DrinkDeck = { g.drink_assets[1], g.drink_assets[1], g.drink_assets[1] }
    for i = 1, 3 do
        g.bottles[i].DrinkData = g.drink_assets[1]
        g.placed_bottles[i].DrinkData = g.drink_assets[1]
    end
    g.enable()
    g.take_messages()

    g.send_to_bridge('{"v":0,"type":"BridgeSyncBoard","match":"m1","turn":1,"choice":"c1","boardHash":"deck_155","slots":[{"slot":0,"drinkId":10,"alcohol":1,"multiplier":1.0,"asset":"BCS_DrinkDataAsset DA_Drink_1"},{"slot":1,"drinkId":20,"alcohol":5,"multiplier":1.0,"asset":"BCS_DrinkDataAsset DA_Drink_5"},{"slot":2,"drinkId":20,"alcohol":5,"multiplier":1.0,"asset":"BCS_DrinkDataAsset DA_Drink_5"}]}')
    check(g.game.DrinkDeck[1].Alcohol == 1 and g.game.DrinkDeck[2].Alcohol == 5 and g.game.DrinkDeck[3].Alcohol == 5,
        "PlayDrinkToBoard guest DrinkDeck synced to [1,5,5] even with 0 glasses on board")
    check(g.bottles[1].DrinkData.Alcohol == 1 and g.bottles[2].DrinkData.Alcohol == 5 and g.bottles[3].DrinkData.Alcohol == 5,
        "PlayDrinkToBoard guest BP_DrinkBoard_C bottles updated from [1,1,1] to [1,5,5] via callable UFunction")
    check(g.placed_bottles[1].DrinkData.Alcohol == 1 and g.placed_bottles[2].DrinkData.Alcohol == 5 and g.placed_bottles[3].DrinkData.Alcohol == 5,
        "PlayDrinkToBoard guest PlacedDrinks updated from [1,1,1] to [1,5,5]")
    check(g.bottles[2].ucs_calls >= 1 and g.bottles[2].update_num_calls >= 1,
        "PlayDrinkToBoard guest called UserConstructionScript & UpdateNumber on ufunc-wrapped bottle methods")

    -- Re-showing DrinkBoard or calling Place() preserves Host's [1, 5, 5].
    g.bottles[2].DrinkData = g.drink_assets[1]
    g.trigger_drink_board_show()
    check(g.bottles[2].DrinkData.Alcohol == 5, "BP_DrinkBoard_C:Show post-hook re-applies synced [1,5,5]")
    g.placed_bottles[3].DrinkData = g.drink_assets[1]
    g.trigger_drink_place()
    check(g.placed_bottles[3].DrinkData.Alcohol == 5, "BP_DrinkPlacementHandler_C:Place post-hook re-applies synced [1,5,5]")
end

do
    -- 3) TwoHands deadlock escape: opponent locked slots 0 and 1, Guest picked slot 2 with TwoHands active ->
    --    2nd GA_MainGameState_SelectGlassPlayer_C is redirected to GA_MainGameState_SelectGlassBartender_C!
    local g = create_harness({ role = "guest", turn = 2 })
    local canceled_twice = false
    g.twice_abilities[1] = object("GA_SkillEffect_SelectGlassTwice_C_0", {
        K2_CancelAbility = ufunc(function() canceled_twice = true end),
    })
    g.enable()
    g.take_messages()

    g.send_to_bridge('{"v":0,"type":"BridgeLockSlot","match":"m1","turn":2,"slot":0}')
    g.send_to_bridge('{"v":0,"type":"BridgeLockSlot","match":"m1","turn":2,"slot":1}')
    g.glasses[3].SelectedBy = g.game.Player -- Guest selected the only remaining free slot (slot 2)

    local redirected = g.trigger_ability_activate("GA_MainGameState_SelectGlassPlayer_C")
    check(redirected == g.bartender_state_cls,
        "TwoHands: 2nd SelectGlassPlayer with 0 free unlocked glasses redirected to SelectGlassBartender")
    check(canceled_twice == true,
        "TwoHands: lingering GA_SkillEffect_SelectGlassTwice_C canceled on redirect")
end

assert(failures == 0, ("%d IAM-86..89 Lua assertion(s) failed"):format(failures))
print("issue3 ingame fixes (IAM-86..89): all assertions passed")
