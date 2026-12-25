"""Generate a 26.4 resource pack with original model definitions, using the game's own textures at runtime."""
import json

TERRAIN = """stone deepslate granite andesite diorite tuff dirt coarse_dirt gravel sand red_sand
sandstone red_sandstone netherrack basalt blackstone calcite dripstone_block end_stone
smooth_basalt soul_soil soul_sand clay mud grass_block""".split()
ORES = [prefix+name+'_ore' for prefix in ('','deepslate_') for name in
        ('coal','iron','copper','gold','redstone','lapis','diamond','emerald')]
ORES += ['nether_gold_ore','nether_quartz_ore','ancient_debris']

def write_pack(z):
    def put(path,data):
        z.writestr(path,json.dumps(data,ensure_ascii=False,separators=(',',':')).encode('utf-8'))
    for lang,labels in {
        'zh_cn':['切换矿透材质包','矿透已开启','矿透已关闭','未找到矿透材质包','材质重载失败'],
        'en_us':['Toggle ore resource pack','Ore view on','Ore view off','Ore pack unavailable','Resource reload failed']
    }.items():
        put('assets/friendsmc_layers/lang/'+lang+'.json',dict(zip(
            ('key.friendsmc.ore','ore.friendsmc.on','ore.friendsmc.off','ore.friendsmc.missing','ore.friendsmc.failed'),labels)))
    base='resourcepacks/ore_view/'
    put(base+'pack.mcmeta',{'pack':{'description':'矿透 · Ore View','min_format':[104,0],'max_format':[104,0]}})
    def block(name,model):
        put(base+'assets/minecraft/blockstates/'+name+'.json',{'variants':{'':{'model':'friendsmc_layers:block/'+model}}})
    def model(name,data):put(base+'assets/friendsmc_layers/models/block/'+name+'.json',data)
    model('clear',{'textures':{'particle':'minecraft:block/stone'},'elements':[]})
    for name in TERRAIN:block(name,'clear')
    for name in ORES:
        block(name,name)
        tex='minecraft:block/'+name
        sides=tex+'_side' if name=='ancient_debris' else tex
        top=tex+'_top' if name=='ancient_debris' else tex
        faces={side:{'texture':'#top' if side in ('up','down') else '#side'}
               for side in ('up','down','east','west','north','south')}
        model(name,{'ambientocclusion':False,'textures':{'particle':sides,'side':sides,'top':top},
            'elements':[{'from':[0,0,0],'to':[16,16,16],'shade':False,'light_emission':15,'faces':faces}]})
