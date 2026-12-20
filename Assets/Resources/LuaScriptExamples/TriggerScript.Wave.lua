Settings = {
    description="Send a ripple through layers, one after another."
}

-- Send a ripple through the layers. Use a negative height for a dipping wave.
-- Leave Layers empty to use all visible layers without triggers.
Parameters = {
    layers = { label = "Layers", type = "layer", allowMultiple = true },
    height = { label = "Height", type = "float", min = -5, max = 5, default = 1 },
    spacing = { label = "Delay per layer", type = "float", min = 0.05, max = 1, default = 0.15 },
    seconds = { label = "Rise time", type = "float", min = 0.1, max = 2, default = 0.45 }
}

local function lift(layer, index)
    Timer:After(index * Parameters.spacing, function()
        if layer.moving or not layer.visible then return end
        local home, rotation = layer.center, layer.rotation
        layer:AnimateTo(home + Vector3.up * Parameters.height, rotation, Parameters.seconds)
        Timer:After(Parameters.seconds, function()
            layer:AnimateTo(home, rotation, Parameters.seconds)
        end)
    end)
end

function OnTrigger()
    local auto = Parameters.layers.count == 0
    local layers = auto and Sketch.layers or Parameters.layers
    local index = 0
    for i = 0, layers.count - 1 do
        local layer = layers[i]
        if layer.visible and (not auto or not layer.hasTriggers) then
            lift(layer, index)
            index = index + 1
        end
    end
end
