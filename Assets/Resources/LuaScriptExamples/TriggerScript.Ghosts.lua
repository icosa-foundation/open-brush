Settings = {
    description="Briefly reveal hidden layers in sequence."
}

-- Hide earlier drawing stages on separate layers. A trail of these memories
-- appears over the finished work, then vanishes in the same order.
-- Leave Layers empty to use hidden layers without triggers.
Parameters = {
    layers = { label = "Layers", type = "layer", allowMultiple = true },
    spacing = { label = "Step time", type = "float", min = 0.1, max = 3, default = 0.5 },
    linger = { label = "Visible seconds", type = "float", min = 0.1, max = 10, default = 1.5 },
    reverse = { label = "Reverse", type = "toggle", default = false }
}

local function haunt(layer, delay)
    Timer:After(delay, function()
        if layer.visible then return end
        layer:Show()
        Timer:After(Parameters.linger, function() layer:Hide() end)
    end)
end

function OnTrigger()
    local auto = Parameters.layers.count == 0
    local layers = auto and Sketch.layers or Parameters.layers
    local delay = 0
    for i = 0, layers.count - 1 do
        local layer = layers[Parameters.reverse and layers.count - 1 - i or i]
        if not layer.visible and (not auto or not layer.hasTriggers) then
            haunt(layer, delay)
            delay = delay + Parameters.spacing
        end
    end
    if delay == 0 then print("Hide some layers to use as ghosts.") end
end
