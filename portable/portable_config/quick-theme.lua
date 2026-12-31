local mp = require 'mp'
local utils = require 'mp.utils'
local file = io.open(mp.command_native({'expand-path','~~/quick-theme.json'}),'rb')
local data
if file then
    data = utils.parse_json(file:read('*a'))
    file:close()
end
-- Retain the default theme if the shared catalog is temporarily unavailable.
if type(data)~='table' or type(data.roles)~='table' or type(data.themes)~='table' then data = {
    roles={'background','panel','hover','selected','line','track','accent','accent_hover','text','muted','scrim','on_accent','tooltip'},
    themes={{'c2','Navy and Periwinkle','0B1940','14254D','253868','34477E','455986','61729E','9AA5FF','BCC4FF','EEF0FF','C3CBEF','050C24','0B1940','403329'}}
} end

local catalog = {choices={}, by_id={}}
local function palette_from(colors, first)
    local palette = {background_rgb='#'..colors[first]}
    for i,role in ipairs(data.roles) do
        local rgb = colors[first+i-1]
        palette[role] = rgb:sub(5,6) .. rgb:sub(3,4) .. rgb:sub(1,2)
    end
    return palette
end

for _,entry in ipairs(data.themes) do
    catalog.choices[#catalog.choices+1] = {entry[1],entry[2]}
    catalog.by_id[entry[1]] = palette_from(entry,3)
end

function catalog.resolve(id)
    if not id then return nil end
    if catalog.by_id[id] then return catalog.by_id[id] end
    local accent,encoded=id:match('^custom1%-(%x+)%-(%x+)$')
    if not accent or #accent~=6 or #encoded~=6*#data.roles then return nil end
    local colors = {}
    for i=1,#encoded,6 do colors[#colors+1]=encoded:sub(i,i+5) end
    local palette = palette_from(colors,1)
    catalog.by_id[id] = palette
    return palette
end

return catalog
