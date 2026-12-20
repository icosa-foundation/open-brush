Settings = {
    description="Replay a hand gesture as a delayed trail of paint."
}

-- Move a hand through the air. Its gesture is painted behind it after a delay.
-- Only the temporary trail survives the recording. Reset clears it.
Parameters = {
    wand = { label = "Use wand hand", type = "toggle", default = false },
    seconds = { label = "Record time", type = "float", min = 1, max = 20, default = 4 },
    delay = { label = "Echo delay", type = "float", min = 0.2, max = 6, default = 1.5 },
    ink = { label = "Ink", type = "color", default = Color:New(0.75, 0.45, 1) },
    width = { label = "Line width", type = "float", min = 0.01, max = 0.5, default = 0.06 }
}

function OnTrigger()
    local hand = Parameters.wand and Wand or Brush
    local samples = {hand.position}
    local finish = App.time + Parameters.seconds
    local function sample()
        local p = hand.position
        if (p - samples[#samples]).magnitude > 0.005 then table.insert(samples, p) end
        if App.time >= finish then Timer:Unset(sample) end
        if #samples > 1 and (#samples >= 5 or App.time >= finish) then
            local echo = Path:New(samples)
            samples = {p}
            Timer:After(Parameters.delay, function()
                echo:DrawPreview("Ink", Parameters.width, Parameters.ink)
            end)
        end
    end
    Timer:Set(sample, 1 / 30)
end
