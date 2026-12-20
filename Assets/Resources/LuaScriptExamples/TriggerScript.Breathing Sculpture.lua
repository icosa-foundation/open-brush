Settings = {
    description="Make layers expand and contract in a gentle rhythm."
}

-- A staggered pulse that settles back into the original composition.
-- Leave Layers empty to breathe all visible parts without triggers.
Parameters = {
    layers = { label = "Layers", type = "layer", allowMultiple = true },
    amount = { label = "Expansion (%)", type = "int", min = 1, max = 100, default = 20 },
    breaths = { label = "Breaths", type = "int", min = 1, max = 10, default = 3 },
    seconds = { label = "Inhale time", type = "float", min = 0.2, max = 5, default = 1.5 },
    spacing = { label = "Layer delay", type = "float", min = 0, max = 1, default = 0.08 }
}

local function breathe(layer, centre, delay)
    local home, rotation = layer.center, layer.rotation
    local radial = home - centre
    if radial.magnitude < 0.001 then radial = Vector3.up end
    local peak = home + radial * (Parameters.amount / 100)
    local inhale = true
    Timer:Set(function()
        layer:AnimateTo(inhale and peak or home, rotation, Parameters.seconds)
        inhale = not inhale
    end, Parameters.seconds, delay, Parameters.breaths * 2)
end

function OnTrigger()
    local auto = Parameters.layers.count == 0
    local layers = auto and Sketch.layers or Parameters.layers
    local parts, centre = {}, Vector3.zero
    for i = 0, layers.count - 1 do
        local layer = layers[i]
        if layer.visible and (not auto or not layer.hasTriggers) then
            if layer.moving then return end
            table.insert(parts, layer)
            centre = centre + layer.center
        end
    end
    if #parts == 0 then return end
    centre = centre / #parts
    for i, layer in ipairs(parts) do
        breathe(layer, centre, (i - 1) * Parameters.spacing)
    end
end
