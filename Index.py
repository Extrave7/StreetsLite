"""Read Streets scene names and exact renderer names offline. Requires UnityPy."""
from collections import Counter
from pathlib import Path
import re
import sys

import UnityPy


GROUPS = {
    'Vegetation': {
        'ash_bush', 'dry_bush', 'dry_bush_box', 'fern', 'fibert_hedge',
        'grass', 'grass_dry', 'privet_hedge', 'reed_fin',
    },
    'Bottles': {
        'wine_bottle', 'champagne_bottle', 'champagne_bottle_broken',
        'wine_bottle_broken', 'bottle_baltika', 'bottle_keries',
        'canned_vegetables', 'jar_norma_tallin', 'dirty_cup_mid',
        'dirty_cup_small', 'paper_cup', 'cup_red',
        'cup_red_lod', 'cup_blue', 'cup', 'coffee_cup', 'paper_cup_set',
        'cooler_bottle', 'bottle_cooler_d', 'dirty_bowl', 'forks', 'fork',
        'spoon', 'dish', 'dish_set', 'dish_1_lod', 'dish_2_lod', 'dishes_d',
        'dirty_plate_big', 'dirty_plate_mid', 'dirty_plate_small', 'soap',
        'pet_bowl', 'pet_drinker', 'cigarette_pack', 'carton',
    },
    'Litter': {
        'cigarette_musor', 'paper', 'decal_paper', 'garbadge_paper_bag',
        'musor_small', 'glass_debris', 'ground_decal_2_debris',
        'glass_shards', 'glass_crush', 'brokenglass_pieces', 'dishes_broken',
        'dishes_broken_set', 'postoffice_paper', 'postoffice_papers_set',
        'garbadge_bags_plastic', 'trash_plastic_bag', 'trashbag', 'garbage_bag',
        'bag_garbage', 'bag_garbage_small', 'bag_garbage_lod', 'bag_garbage_small_lod',
        'cardboard_box_broken', 'cardboard_box_01_broken', 'broken_tile',
    },
    'Road': {
        'road_garbage_a', 'road_garbage_b', 'road_garbage_c',
        'reserve_road_garbage_a', 'reserve_road_garbage_b',
        'reserve_road_garbage_d', 'garbage_set', 'goshan_garbage',
        'package_garbage_set',
        'debris', 'debris_rubble_pile', 'debris_rubble_pile_01_a', 'debris_rubble_pile_01_b',
        'debris_concrete', 'debris_concrete_01_rezerv', 'plaster_debris', 'plaster_debris_decal',
        'plaster_debris_group', 'brick_rubble', 'bricks_rubble', 'garbage_set_big',
        'garbage_parking', 'garbage_parking_03_bookbox', 'garbage_stone', 'garbage_wood',
        'garbage_mix1_set', 'garbage_mix2_set', 'garbage_mix3_set', 'garbage_mix4_set',
        'garbage_mix5_set', 'garbage_mix_k6_set', 'sack_construction_garbage',
        'trash_pile_1x', 'trash_pile_2x', 'trash_pile_05x', 'trash_pile_corner_in_2x',
        'trash_pile_corner_in_3x', 'trash_pile_corner_out_2x', 'trash_pile_corner_out_3x',
        'bag_garbage_pile', 'ladder_garbage', 'mall_garbage_cloth', 'boot_garbage_set',
        'city_food_trash_pile_decal', 'techlight_garbage', 'garbage_paints_heap',
        'battary_garbage', 'reserve_road_garbage_с', 'sexshop_garbage',
    },
    'Backdrop': {
        'city_skyscrapers_background', 'building_515_3_far_imposters',
        'bulding_515_3_far', 'bulding_515_3_far_imposters', 'bulding_515_3_far_shadow_lod',
        'ne_02_background', 'razvedchikov_area_l_background',
        'senator_a_background', 'senator_b_background', 'senator_c_background',
    },
}
SUFFIX = re.compile(r'(?: ?[(][0-9]+[)]|[ _-]?(?:lod[0-9]+|shadows?|[0-9]+))+$')


def scene_names(path):
    # Reading bytes in isolation prevents UnityPy from loading external textures.
    objects = UnityPy.load(path.read_bytes()).objects
    names = {obj.path_id: obj.peek_name() for obj in objects if obj.type.name == 'GameObject'}
    return Counter(names[obj.read().m_GameObject.path_id] for obj in objects
                   if obj.type.name == 'MeshRenderer')


def build(data, target):
    build_info = UnityPy.load((data / 'globalgamemanagers').read_bytes())
    settings = next(obj.read() for obj in build_info.objects if obj.type.name == 'BuildSettings')
    categories = {name: group for group, names in GROUPS.items() for name in names}
    matches = {}
    scenes = set()
    totals = Counter()
    scanned = 0
    for index, scene in enumerate(settings.scenes):
        if '/locations/city/' not in scene.lower():
            continue
        counts = scene_names(data / f'level{index}')
        scanned += sum(counts.values())
        if Path(scene).stem.lower().endswith(('_building_back', '_buildings_back')):
            scenes.add(Path(scene).stem)
        for name, count in counts.items():
            group = categories.get(SUFFIX.sub('', name.lower()))
            if group:
                matches[name] = group
                scenes.add(Path(scene).stem)
                totals[group] += count
    if set(totals) != set(GROUPS):
        raise ValueError('Incomplete Streets renderer index, check the game build')
    rows = [f'Scene\t{name}' for name in sorted(scenes)]
    rows.extend(f'{group}\t{name}' for name, group in sorted(matches.items()))
    target.write_text('\n'.join(rows) + '\n', encoding='utf-8')
    print(f'Scanned {scanned} renderers, {len(scenes)} matching scenes, {len(matches)} exact names')
    print(dict(totals))


if __name__ == '__main__':
    build(Path(sys.argv[1]), Path(sys.argv[2]))
