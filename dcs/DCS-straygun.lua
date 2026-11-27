-- DCS-straygun.lua  (Straygun 3.5 - replacement for Bamseco Raygun 2.4/2.5 export)
-- Loaded from Saved Games\DCS\Scripts\Export.lua by:
--   local dcsSg=require('lfs');dofile(dcsSg.writedir()..[[Scripts\DCS-straygun.lua]])
--
-- Sends "<simid>:*:404=1.0" (on), "404=0.0" (off) or "404=0.5" (flashing) over UDP
-- to 127.0.0.1:8124 whenever the master caution/warning state changes (plus a 1 s
-- keep-alive). Straygun flashes the UFC lamp itself for 0.5; the original
-- Raygun.exe ignores 0.5 and keeps the lamp as it was.
--
-- Lamp argument numbers were taken from the DCS-BIOS cockpit maps
-- (github.com/DCS-Skunkworks/dcs-bios). Aircraft not in the table (Flaming
-- Cliffs, most mods, aircraft without a master lamp) fall back to the generic
-- LoGetMCPState() master-warning flag.

-- Performance: the cockpit is sampled 10x per second (not every frame) and the aircraft
-- type is checked every 2 s. A flashing cockpit lamp is reported once as "flashing"
-- instead of once per blink; the UFC blink itself is timed by Straygun.

-- Load once per mission: a second dofile() into the same Lua state would chain our
-- export functions to themselves and double the per-frame work.
if STRAYGUN_EXPORT_LOADED then return end
STRAYGUN_EXPORT_LOADED = true

local RgHost = "127.0.0.1"
local RgPort = 8124
local RgKeepAlive    = 1.0  -- s, resend unchanged state this often
local RgPollInterval = 0.1  -- s, cockpit sampling period (10 Hz)
local RgDetectEvery  = 2.0  -- s, aircraft type check period
local RgHoldOn       = 1.0  -- s, keep lamp ON after it was last seen lit
local RgFlashWindow  = 2.0  -- s, the lamp counts as flashing if it changed >= 2x in this window
local RgMaxErrorLogs = 5    -- log at most this many errors per mission

-- Decoders: how to tell from a cockpit argument value whether the lamp is lit.
local function lit(v) return v > 0.05 end
-- Ka-50: arg 44 carries the button position (0 / 0.3) plus the LED (+0.1).
local function ka50_led(v) local n = math.floor(v * 10 + 0.5) return n % 2 == 1 end

-- Master caution / master warning lamps per aircraft type (LoGetSelfData().Name).
-- All listed lamps are OR'ed together, so multi-seat aircraft light up from
-- either cockpit.
local RgLamps = {}
local function def(names, args, decode)
	for _, n in ipairs(names) do RgLamps[n] = { args = args, decode = decode or lit } end
end

-- Jets
def({"A-10C", "A-10C_2"},                         {404})                     -- UFC master caution
def({"A-29B"},                                    {205, 206})                -- warning, caution
def({"A-4E-C"},                                   {860, 861, 862, 863, 864, 865, 150, 156, 159}) -- caution ladder, oil low, LAWS, fire
def({"AJS37"},                                    {444, 445})                -- huvudvarning L/R
def({"AV8BNA"},                                   {196, 197})                -- master caution, master warning
def({"C-101CC"},                                  {172})                     -- front caution
def({"F-14A-95-GR", "F-14A-135-GR", "F-14A-135-GR-Early", "F-14B", "F-14BU"}, {9200, 2200}) -- pilot, RIO
def({"F-15ESE"},                                  {402, 1177})               -- front, rear master caution
def({"F-16C_50", "F-16D_50", "F-16D_50_NS", "F-16D_52", "F-16D_52_NS",
     "F-16D_Barak_30", "F-16D_Barak_40", "F-16I", "F-16C 50"}, {117})
def({"F-4E-45MC"},                                {218, 219})                -- pilot, WSO
def({"F-5E-3"},                                   {169})
def({"FA-18C_hornet", "EA-18G", "FA-18E", "FA-18F"}, {13})
def({"JF-17"},                                    {130})                     -- master warning
def({"L-39C", "L-39ZA"},                          {253, 455})                -- front, rear
def({"M-2000C", "M-2000D"},                       {199, 200})                -- PANNE amber, red
def({"MB-339A", "MB-339APAN", "MB-339PAN"},       {209})
def({"MiG-21Bis"},                                {542})
def({"MiG-29 Fulcrum"},                           {445})
def({"T-45"},                                     {135})                     -- master alert
-- Helicopters / transports
def({"AH-64D_BLK_II"},                            {424, 425, 806, 808})      -- PLT/CPG master warning + caution
def({"C-130J-30"},                                {4045, 4046})              -- master warning, caution
def({"CH-47Fbl1"},                                {1394, 1392})              -- pilot, copilot
def({"Ka-50", "Ka-50_3"},                         {44}, ka50_led)
def({"MH-60R", "UH-60L"},                         {313})
def({"SA342L", "SA342M", "SA342Minigun", "SA342Mistral"}, {303})           -- ALARME lamp
def({"UH-1H"},                                    {277})

local RgSimID = string.format("%08x", os.time())
local Rgc, RgAircraft, RgEntry
local RgLast, RgLastSendTime = nil, -1e9
local RgNextPoll, RgNextDetect, RgLastLit = 0, 0, -1e9
local RgPrevLit, RgChanges = nil, {}   -- recent on/off change times, for flash detection
local RgErrorCount = 0

local PastExport = {
	LuaExportStart = LuaExportStart,
	LuaExportStop = LuaExportStop,
	LuaExportAfterNextFrame = LuaExportAfterNextFrame,
}

local function RgNow()
	return LoGetModelTime and LoGetModelTime() or 0
end

-- state: "1.0" on, "0.0" off, "0.5" flashing
local function RgSend(state, now, force)
	if not force and state == RgLast and (now - RgLastSendTime) < RgKeepAlive then return end
	RgLast, RgLastSendTime = state, now
	if Rgc then Rgc:send(RgSimID .. ":*:404=" .. state .. "\n") end
end

local function RgDetect()
	local self = LoGetSelfData()
	if not self then return false end
	if self.Name ~= RgAircraft then
		RgAircraft = self.Name
		RgEntry = RgLamps[self.Name]
		RgLastLit, RgPrevLit, RgChanges = -1e9, nil, {}
		log.write('STRAYGUN.EXPORT', log.INFO, 'aircraft: ' .. tostring(self.Name) ..
			(RgEntry and '' or ' (no lamp table, using LoGetMCPState)'))
	end
	return true
end

local function RgMasterCaution()
	if RgEntry then
		local dev = GetDevice(0)
		if dev then
			dev:update_arguments()
			for _, arg in ipairs(RgEntry.args) do
				if RgEntry.decode(dev:get_argument_value(arg)) then return true end
			end
			return false
		end
	end
	local mcp = LoGetMCPState and LoGetMCPState()
	return mcp ~= nil and mcp.MasterWarning == true
end

local function RgStep(now)
	if now >= RgNextDetect or not RgAircraft then
		RgNextDetect = now + RgDetectEvery
		if not RgDetect() then return end
	end
	local lit = RgMasterCaution()
	if lit then RgLastLit = now end
	if RgPrevLit ~= nil and lit ~= RgPrevLit then RgChanges[#RgChanges + 1] = now end
	RgPrevLit = lit
	while RgChanges[1] and now - RgChanges[1] > RgFlashWindow do table.remove(RgChanges, 1) end
	local state
	if #RgChanges >= 2 then state = "0.5"                      -- flashing
	elseif (now - RgLastLit) <= RgHoldOn then state = "1.0"     -- on
	else state = "0.0" end                                      -- off
	RgSend(state, now)
end

function LuaExportStart()
	package.path  = package.path .. ";.\\LuaSocket\\?.lua"
	package.cpath = package.cpath .. ";.\\LuaSocket\\?.dll"
	local socket = require("socket")
	Rgc = socket.udp()
	Rgc:setpeername(RgHost, RgPort)
	Rgc:settimeout(0)
	RgAircraft, RgEntry, RgLast = nil, nil, nil
	RgLastSendTime, RgNextPoll, RgNextDetect, RgLastLit, RgErrorCount = -1e9, 0, 0, -1e9, 0
	RgPrevLit, RgChanges = nil, {}

	if PastExport.LuaExportStart then PastExport.LuaExportStart() end
end

function LuaExportAfterNextFrame()
	local now = RgNow()
	-- (now < RgNextPoll - 1) catches the model clock restarting at a new mission
	if now >= RgNextPoll or now < RgNextPoll - 1 then
		RgNextPoll = now + RgPollInterval
		local ok, err = pcall(RgStep, now)
		if not ok and RgErrorCount < RgMaxErrorLogs then
			RgErrorCount = RgErrorCount + 1
			log.write('STRAYGUN.EXPORT', log.ERROR, tostring(err))
		end
	end

	if PastExport.LuaExportAfterNextFrame then PastExport.LuaExportAfterNextFrame() end
end

function LuaExportStop()
	pcall(RgSend, "0.0", RgNow(), true)
	if Rgc then Rgc:close(); Rgc = nil end

	if PastExport.LuaExportStop then PastExport.LuaExportStop() end
end
