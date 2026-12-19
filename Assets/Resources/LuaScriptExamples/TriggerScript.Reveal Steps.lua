-- Hide layers named "Step 1", "Step 2", etc. Keep the trigger on Main.
-- Build up a drawing in layer order, then clear the steps to start again.
function OnTrigger()
    local layers = Sketch.layers
    local steps = {}
    for i = 0, layers.count - 1 do
        local layer = layers[i]
        if layer.name:match("^Step ") then
            if not layer.visible then
                layer:Show()
                return
            end
            table.insert(steps, layer)
        end
    end

    if #steps == 0 then
        print("Name your step layers Step 1, Step 2, etc.")
    end
    for _, step in ipairs(steps) do step:Hide() end
end
