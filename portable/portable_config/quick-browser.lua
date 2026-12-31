local mp = require 'mp'
local utils = require 'mp.utils'
local dir = os.getenv('QUICKMPV_BROWSER_SESSION')
if dir then
    local timer
    timer = mp.add_periodic_timer(.12,function()
        local files = utils.readdir(dir, 'files')
        if not files then timer:kill();return end
        table.sort(files)
        for _,name in ipairs(files) do
            if name:match('^%d+%.json$') then
                local path = utils.join_path(dir,name)
                local file = io.open(path,'rb')
                if file then
                    local raw = file:read(1048577)
                    file:close()
                    os.remove(path)
                    local request = raw and #raw<=1048576 and utils.parse_json(raw)
                    if type(request)=='table' and type(request.paths)=='table' then
                        for i,item in ipairs(request.paths) do
                            if type(item)=='string' and item:match('^%a:[/\\]') then
                                mp.commandv('loadfile',item,request.replace and i==1 and 'replace' or 'append-play')
                            elseif type(item)=='string' and item:sub(1,2)=='\\\\' then
                                mp.commandv('loadfile',item,request.replace and i==1 and 'replace' or 'append-play')
                            end
                        end
                    end
                end
            end
        end
    end)
end

return function(theme)
    local path = mp.command_native({'expand-path','~~/../QuickMPV.exe'})
    mp.command_native_async({name='subprocess',args={path,'--browse','','--theme',theme or ''},detach=true,playback_only=false},function(ok)
        if not ok then mp.osd_message('Could not open the media browser.',4) end
    end)
end
