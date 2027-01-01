Settings = {
    description="Reveal one more layer at a time, then start over."
}

-- Show the next hidden layer. When all are visible, hide them to start again.
-- Layers with triggers stay untouched so the controls remain available.
function OnTrigger()
    local layers = Sketch.layers
    local steps = {}
    for i = 0, layers.count - 1 do
        local layer = layers[i]
        if not layer.hasTriggers then
            if not layer.visible then
                layer:Show()
                return
            end
            table.insert(steps, layer)
        end
    end

    if #steps == 0 then
        print("Add a layer without a trigger to reveal steps.")
    end
    for _, step in ipairs(steps) do step:Hide() end
end
