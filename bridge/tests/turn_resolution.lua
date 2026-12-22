-- Run with Lua 5.4: lua bridge/tests/turn_resolution.lua [path/to/main.lua]
-- Run the real bridge with UE4SS doubles and an in-memory IPC spool.
local test_dir = arg[0]:match("^(.*[/\\])") or "./"
local bridge_path = arg[1] or test_dir .. "../PukeyBridge/Scripts/main.lua"
local drink_hook = "/Script/Bacchus.BCS_DrinkerStatusComponent:Drink"
local ability_hook = "/Script/Bacchus.BCS_AbilitySystemFunctionLibrary:GiveAbilityAndActivateOnceWithEventData"
local shuffle_hook = "/Script/Bacchus.BCS_GlassPlacementHandler:Shuffle"

local function object(name, fields)
    fields.IsValid = function() return true end
    fields.GetFullName = function() return name end
    return fields
end

local function context(value)
    return { get = function() return value end }
end

local function field(message, name)
    local key = '"' .. name .. '"%s*:%s*'
    return message:match(key .. '"([^"]*)"') or message:match(key .. "([%w-]+)")
end

local function fixture(a, b)
    local function status(name, current)
        return object(name, { AlcoholCurrent = current, AlcoholMax = 18, bBusted = false })
    end
    local game = object("BCS_MainGameSubsystem Game", { CurrentTurn = 4 })
    local drinkers = {}
    local function seat_drinkers(player, bartender)
        drinkers.A, drinkers.B = status("PlayerStatus", player), status("BartenderStatus", bartender)
        game.Player = object("Player", { DrinkerStatus = drinkers.A })
        game.Bartender = object("Bartender", { DrinkerStatus = drinkers.B })
    end
    seat_drinkers(a, b)
    local hooks, keys, files, published = {}, {}, {}, {}
    local env = setmetatable({
        Key = { F5 = 5, F6 = 6, F8 = 8 },
        RegisterKeyBind = function(key, callback) keys[key] = callback end,
        RegisterHook = function(path, pre, post) hooks[path] = { pre = pre, post = post } end,
        ExecuteInGameThread = function(callback) callback() end,
        LoopAsync = function() end,
        FindFirstOf = function(class) return class == "BCS_MainGameSubsystem" and game or nil end,
        print = function() end,
        package = {}, -- Do not load the optional Steam DLL.
        io = { open = function(path, mode)
            if mode ~= "wb" then return nil end
            files[path] = ""
            return {
                write = function(_, data) files[path] = files[path] .. data end,
                flush = function() end,
                close = function() end,
            }
        end },
        os = {
            getenv = function(key)
                return ({ PUKEY_MATCH_ID = "test", PUKEY_ROLE = "host", PUKEY_IPC_DIR = "memory" })[key]
            end,
            time = function() return 0 end,
            remove = function(path) files[path] = nil; return true end,
            rename = function(from, to)
                assert(to:match("^memory\\to_sidecar\\.*%.json$"), to)
                published[#published + 1] = assert(files[from], from)
                files[from] = nil
                return true
            end,
        },
    }, { __index = _G })
    assert(loadfile(bridge_path, "t", env))()
    local function enable()
        assert(keys[env.Key.F6])()
        assert(#published == 1 and field(published[1], "phase") == "TurnStart", "missing host TurnStart")
        published = {} -- The start snapshot is not a turn result.
    end
    enable()

    return {
        reseat_after_f8 = function(player, bartender)
            assert(keys[env.Key.F8])()
            seat_drinkers(player, bartender) -- The subsystem and CurrentTurn are reused.
            assert(hooks[shuffle_hook].post)()
            enable()
        end,
        drink = function(side, amount)
            local st = assert(drinkers[side])
            local hook = assert(hooks[drink_hook])
            local ctx = context(st)
            hook.pre(ctx)
            st.AlcoholCurrent = st.AlcoholCurrent + amount
            st.bBusted = st.AlcoholCurrent >= st.AlcoholMax
            hook.post(ctx)
        end,
        ability = function(class)
            assert(hooks[ability_hook].pre)(nil, nil, context(object(class, {})))
        end,
        take_messages = function()
            local messages = published
            published = {}
            return messages
        end,
    }
end

local failures = 0
local function check(condition, message)
    if not condition then
        failures = failures + 1
        io.stderr:write(message, "\n")
    end
end

local function expect_silence(bridge, label)
    local messages = bridge.take_messages()
    check(#messages == 0, label .. ": expected no snapshot after first Drink; got " .. table.concat(messages, ", "))
end

local function expect_snapshot(bridge, label, phase, a, b, a_bust, b_bust)
    local messages = bridge.take_messages()
    local expected = {
        type = "BridgeTurnResolved", phase = phase, match = "test", turn = 4, choice = "c1",
        playerAlcohol = a, bartenderAlcohol = b, playerAlcoholMax = 18, bartenderAlcoholMax = 18,
        playerBusted = a_bust, bartenderBusted = b_bust,
    }
    check(#messages == 1, label .. ": expected one " .. phase .. " snapshot, got " .. #messages)
    if messages[1] then
        for key, value in pairs(expected) do
            local actual = field(messages[1], key)
            check(actual == tostring(value), ("%s: expected %s=%s, got %s"):format(label, key, value, actual))
        end
    end
end

for _, case in ipairs({
    { "draw, B first", "B", 10, "A", 10, 25, 25, true, true },
    { "draw, A first", "A", 10, "B", 10, 25, 25, true, true },
    { "only B busts", "B", 10, "A", 2, 17, 25, false, true },
    { "only A busts", "A", 10, "B", 2, 25, 17, true, false },
}) do
    local label, first, first_amount, second, second_amount, a, b, a_bust, b_bust = table.unpack(case)
    local bridge = fixture(15, 15)
    bridge.drink(first, first_amount)
    expect_silence(bridge, label)
    bridge.drink(second, second_amount)
    expect_snapshot(bridge, label, "TurnResolved", a, b, a_bust, b_bust)
end

do
    local bridge = fixture(4, 5)
    bridge.drink("A", 5)
    expect_silence(bridge, "normal turn")
    bridge.drink("B", 9)
    expect_snapshot(bridge, "normal turn", "TurnResolved", 9, 14, false, false)
end

do
    local bridge = fixture(11, 11)
    bridge.ability("GA_SkillEffect_SelectGlassTwice_C")
    local messages = bridge.take_messages()
    check(#messages == 1 and field(messages[1], "type") == "BridgePlayerUsedTwoHands", "Two Hands not activated")
    bridge.drink("A", -3)
    expect_silence(bridge, "Two Hands")
    bridge.drink("B", -3 + 5) -- Both glasses are applied in one Drink on this side.
    expect_snapshot(bridge, "Two Hands", "TurnResolved", 8, 13, false, false)
end

do
    local bridge = fixture(15, 15)
    bridge.drink("B", 10)
    expect_silence(bridge, "explicit BustBartender")
    bridge.ability("GA_MainGameState_BustBartender_C") -- No Player Drink callback.
    expect_snapshot(bridge, "explicit BustBartender", "BustBartender", 15, 25, false, true)
end

do
    local bridge = fixture(10, 10)
    bridge.drink("A", 5)
    expect_silence(bridge, "old table")
    bridge.drink("B", 5)
    expect_snapshot(bridge, "old table", "TurnResolved", 15, 15, false, false)

    bridge.reseat_after_f8(15, 15)
    bridge.drink("B", 10)
    expect_silence(bridge, "new table after F8, same CurrentTurn")
    bridge.drink("A", 10)
    expect_snapshot(bridge, "new table after F8, same CurrentTurn", "TurnResolved", 25, 25, true, true)
end

assert(failures == 0, ("%d turn-resolution assertion(s) failed"):format(failures))
print("turn resolution: 8 cases passed")
