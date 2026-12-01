using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using RvtParamSwapper.Core.Binary;

namespace RvtParamSwapper.Core.Services
{
    /// <summary>
    /// Canonical mapping between Revit Forge Spec TypeIds, pre-Forge UnitType codes,
    /// FOP DATATYPE tokens, and Revit StorageTypes.
    /// Synchronized with Python rvt_swapper.rvt_param_inspector and verified empirically across Revit 2020–2027.
    /// </summary>
    public static class FopDataTypeCatalog
    {
        private static readonly Regex VersionSuffixRegex = new Regex(@"-\d+(?:\.\d+)*$", RegexOptions.Compiled);

        private static readonly Dictionary<string, string> ForgePrefixToFopType =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                // Core / String / Boolean / Int / Reference
                ["autodesk.spec:spec.string"] = "TEXT",
                ["autodesk.spec.string:text"] = "TEXT",
                ["autodesk.spec.aec:multilineText"] = "MULTILINETEXT",
                ["autodesk.spec.string:multilineText"] = "MULTILINETEXT",
                ["autodesk.spec.string:url"] = "URL",
                ["autodesk.spec:spec.bool"] = "YESNO",
                ["autodesk.spec.boolean:yesno"] = "YESNO",
                ["autodesk.spec:spec.int64"] = "INTEGER",
                ["autodesk.spec:int64"] = "INTEGER",
                ["autodesk.spec.aec:integer"] = "INTEGER",
                ["autodesk.spec:number"] = "NUMBER",
                ["autodesk.spec.aec:number"] = "NUMBER",
                ["autodesk.spec.aec:material"] = "MATERIAL",
                ["autodesk.spec.revit:material"] = "MATERIAL",
                ["autodesk.spec.reference:image"] = "IMAGE",
                ["autodesk.spec.revit:image"] = "IMAGE",
                ["autodesk.spec.revit:familyType"] = "FAMILYTYPE",
                ["autodesk.spec.aec.electrical:loadClassification"] = "LOADCLASSIFICATION",
                ["autodesk.spec.revit:loadClassification"] = "LOADCLASSIFICATION",
                ["autodesk.spec.aec:fillPattern"] = "FILL_PATTERN",

                // Common / AEC
                ["autodesk.spec.aec:length"] = "LENGTH",
                ["autodesk.spec.aec:area"] = "AREA",
                ["autodesk.spec.aec:volume"] = "VOLUME",
                ["autodesk.spec.aec:angle"] = "ANGLE",
                ["autodesk.spec.aec:siteAngle"] = "SITE_ANGLE",
                ["autodesk.spec.aec:slope"] = "SLOPE",
                ["autodesk.spec.aec:currency"] = "CURRENCY",
                ["autodesk.spec.measurable:currency"] = "CURRENCY",
                ["autodesk.spec.aec:mass"] = "MASS",
                ["autodesk.spec.aec:massDensity"] = "MASS_DENSITY",
                ["autodesk.spec.aec:massPerUnitArea"] = "MASS_PER_UNIT_AREA",
                ["autodesk.spec.aec:massPerUnitLength"] = "MASS_PER_UNIT_LENGTH",
                ["autodesk.spec.aec:massEquivalent"] = "MASS_EQUIVALENT",
                ["autodesk.spec.aec:massEquivalentPerUnitArea"] = "MASS_EQUIVALENT_PER_UNIT_AREA",
                ["autodesk.spec.aec:massEquivalentPerUnitLength"] = "MASS_EQUIVALENT_PER_UNIT_LENGTH",
                ["autodesk.spec.aec:massEquivalentPerUnitMass"] = "MASS_EQUIVALENT_PER_UNIT_MASS",
                ["autodesk.spec.aec:massEquivalentPerUnitPower"] = "MASS_EQUIVALENT_PER_UNIT_POWER",
                ["autodesk.spec.aec:massEquivalentPerUnitVolume"] = "MASS_EQUIVALENT_PER_UNIT_VOLUME",
                ["autodesk.spec.aec:speed"] = "SPEED",
                ["autodesk.spec.aec:time"] = "TIMEINTERVAL",
                ["autodesk.spec.aec:distance"] = "DISTANCE",
                ["autodesk.spec.aec:rotationAngle"] = "ROTATION_ANGLE",
                ["autodesk.spec.aec:sheetLength"] = "PAPER LENGTH",
                ["autodesk.spec.aec:decimalSheetLength"] = "PEN SIZE",
                ["autodesk.spec.aec:costPerArea"] = "COST_PER_AREA",
                ["autodesk.spec.aec:numberOfPoles"] = "NOOFPOLES",
                ["autodesk.spec:custom"] = "CUSTOM",

                // Structural
                ["autodesk.spec.aec.structural:reinforcementLength"] = "REINFORCEMENT_LENGTH",
                ["autodesk.spec.aec.structural:barDiameter"] = "BAR_DIAMETER",
                ["autodesk.spec.aec.structural:reinforcementArea"] = "REINFORCEMENT_AREA",
                ["autodesk.spec.aec.structural:reinforcementAreaPerUnitLength"] = "REINFORCEMENT_AREA_PER_UNIT_LENGTH",
                ["autodesk.spec.aec.structural:reinforcementVolume"] = "REINFORCEMENT_VOLUME",
                ["autodesk.spec.aec.structural:reinforcementSpacing"] = "REINFORCEMENT_SPACING",
                ["autodesk.spec.aec.structural:reinforcementCover"] = "REINFORCEMENT_COVER",
                ["autodesk.spec.aec.structural:force"] = "FORCE",
                ["autodesk.spec.aec.structural:forceScale"] = "FORCE_SCALE",
                ["autodesk.spec.aec.structural:linearForce"] = "LINEAR_FORCE",
                ["autodesk.spec.aec.structural:linearForceScale"] = "LINEAR_FORCE_SCALE",
                ["autodesk.spec.aec.structural:areaForce"] = "AREA_FORCE",
                ["autodesk.spec.aec.structural:areaForceScale"] = "AREA_FORCE_SCALE",
                ["autodesk.spec.aec.structural:moment"] = "MOMENT",
                ["autodesk.spec.aec.structural:momentScale"] = "MOMENT_SCALE",
                ["autodesk.spec.aec.structural:linearMoment"] = "LINEAR_MOMENT",
                ["autodesk.spec.aec.structural:linearMomentScale"] = "LINEAR_MOMENT_SCALE",
                ["autodesk.spec.aec.structural:stress"] = "STRESS",
                ["autodesk.spec.aec.structural:unitWeight"] = "UNIT_WEIGHT",
                ["autodesk.spec.aec.structural:weight"] = "WEIGHT",
                ["autodesk.spec.aec.structural:weightPerUnitLength"] = "WEIGHT_PER_UNIT_LENGTH",
                ["autodesk.spec.aec.structural:mass"] = "MASS",
                ["autodesk.spec.aec.structural:massPerUnitLength"] = "MASS_PER_UNIT_LENGTH",
                ["autodesk.spec.aec.structural:massPerUnitArea"] = "MASS_PER_UNIT_AREA",
                ["autodesk.spec.aec.structural:displacement"] = "DISPLACEMENT/DEFLECTION",
                ["autodesk.spec.aec.structural:rotation"] = "ROTATION",
                ["autodesk.spec.aec.structural:period"] = "PERIOD",
                ["autodesk.spec.aec.structural:pulsation"] = "PULSATION",
                ["autodesk.spec.aec.structural:frequency"] = "STRUCTURAL_FREQUENCY",
                ["autodesk.spec.aec.structural:velocity"] = "VELOCITY",
                ["autodesk.spec.aec.structural:acceleration"] = "ACCELERATION",
                ["autodesk.spec.aec.structural:energy"] = "ENERGY",
                ["autodesk.spec.aec.structural:crackWidth"] = "CRACK_WIDTH",
                ["autodesk.spec.aec.structural:sectionDimension"] = "SECTION_DIMENSION",
                ["autodesk.spec.aec.structural:sectionProperty"] = "SECTION_PROPERTY",
                ["autodesk.spec.aec.structural:sectionArea"] = "SECTION_AREA",
                ["autodesk.spec.aec.structural:sectionModulus"] = "SECTION_MODULUS",
                ["autodesk.spec.aec.structural:momentOfInertia"] = "MOMENT_OF_INERTIA",
                ["autodesk.spec.aec.structural:warpingConstant"] = "WARPING_CONSTANT",
                ["autodesk.spec.aec.structural:thermalExpansionCoefficient"] = "THERMAL_EXPANSION_COEFFICIENT",
                ["autodesk.spec.aec.structural:surfaceAreaPerUnitLength"] = "SURFACE_AREA",
                ["autodesk.spec.aec.structural:pointSpringCoefficient"] = "POINT_SPRING_COEFFICIENT",
                ["autodesk.spec.aec.structural:lineSpringCoefficient"] = "LINEAR_SPRING_COEFFICIENT",
                ["autodesk.spec.aec.structural:areaSpringCoefficient"] = "AREA_SPRING_COEFFICIENT",
                ["autodesk.spec.aec.structural:rotationalPointSpringCoefficient"] = "ROTATIONAL_POINT_SPRING_COEFFICIENT",
                ["autodesk.spec.aec.structural:rotationalLineSpringCoefficient"] = "ROTATIONAL_LINEAR_SPRING_COEFFICIENT",

                // HVAC
                ["autodesk.spec.aec.hvac:airFlow"] = "HVAC_AIR_FLOW",
                ["autodesk.spec.aec.hvac:airFlowDensity"] = "HVAC_AIRFLOW_DENSITY",
                ["autodesk.spec.aec.hvac:airFlowDividedByCoolingLoad"] = "HVAC_AIRFLOW_DIVIDED_BY_COOLING_LOAD",
                ["autodesk.spec.aec.hvac:airFlowDividedByVolume"] = "HVAC_AIRFLOW_DIVIDED_BY_VOLUME",
                ["autodesk.spec.aec.hvac:angularSpeed"] = "HVAC_ANGULAR_SPEED",
                ["autodesk.spec.aec.hvac:areaDividedByCoolingLoad"] = "HVAC_AREA_DIVIDED_BY_COOLING_LOAD",
                ["autodesk.spec.aec.hvac:areaDividedByHeatingLoad"] = "HVAC_AREA_DIVIDED_BY_HEATING_LOAD",
                ["autodesk.spec.aec.hvac:velocity"] = "HVAC_VELOCITY",
                ["autodesk.spec.aec.hvac:pressure"] = "HVAC_PRESSURE",
                ["autodesk.spec.aec.hvac:temperature"] = "HVAC_TEMPERATURE",
                ["autodesk.spec.aec.hvac:temperatureDifference"] = "HVAC_TEMPERATURE_DIFFERENCE",
                ["autodesk.spec.aec.hvac:power"] = "HVAC_POWER",
                ["autodesk.spec.aec.hvac:powerDensity"] = "HVAC_POWER_DENSITY",
                ["autodesk.spec.aec.hvac:powerPerFlow"] = "HVAC_POWER_PER_FLOW",
                ["autodesk.spec.aec.hvac:flowPerPower"] = "HVAC_FLOW_PER_POWER",
                ["autodesk.spec.aec.hvac:density"] = "HVAC_DENSITY",
                ["autodesk.spec.aec.hvac:diffusivity"] = "HVAC_DIFFUSIVITY",
                ["autodesk.spec.aec.hvac:friction"] = "HVAC_FRICTION",
                ["autodesk.spec.aec.hvac:ductSize"] = "HVAC_DUCT_SIZE",
                ["autodesk.spec.aec.hvac:ductInsulationThickness"] = "HVAC_DUCT_INSULATION_THICKNESS",
                ["autodesk.spec.aec.hvac:ductLiningThickness"] = "HVAC_DUCT_LINING_THICKNESS",
                ["autodesk.spec.aec.hvac:crossSection"] = "HVAC_CROSS_SECTION",
                ["autodesk.spec.aec.hvac:roughness"] = "HVAC_ROUGHNESS",
                ["autodesk.spec.aec.hvac:viscosity"] = "HVAC_VISCOSITY",
                ["autodesk.spec.aec.hvac:coolingLoad"] = "HVAC_COOLING_LOAD",
                ["autodesk.spec.aec.hvac:coolingLoadDividedByArea"] = "HVAC_COOLING_LOAD_DIVIDED_BY_AREA",
                ["autodesk.spec.aec.hvac:coolingLoadDividedByVolume"] = "HVAC_COOLING_LOAD_DIVIDED_BY_VOLUME",
                ["autodesk.spec.aec.hvac:heatingLoad"] = "HVAC_HEATING_LOAD",
                ["autodesk.spec.aec.hvac:heatingLoadDividedByArea"] = "HVAC_HEATING_LOAD_DIVIDED_BY_AREA",
                ["autodesk.spec.aec.hvac:heatingLoadDividedByVolume"] = "HVAC_HEATING_LOAD_DIVIDED_BY_VOLUME",
                ["autodesk.spec.aec.hvac:heatGain"] = "HVAC_HEAT_GAIN",
                ["autodesk.spec.aec.hvac:factor"] = "HVAC_FACTOR",
                ["autodesk.spec.aec.hvac:massPerTime"] = "HVAC_MASS_PER_TIME",
                ["autodesk.spec.aec.hvac:slope"] = "HVAC_SLOPE",

                // Energy
                ["autodesk.spec.aec.energy:energy"] = "HVAC_ENERGY",
                ["autodesk.spec.aec.energy:heatCapacityPerArea"] = "HVAC_HEAT_CAPACITY_PER_AREA",
                ["autodesk.spec.aec.energy:heatTransferCoefficient"] = "HVAC_COEFFICIENT_OF_HEAT_TRANSFER",
                ["autodesk.spec.aec.energy:isothermalMoistureCapacity"] = "HVAC_ISOTHERMAL_MOISTURE_CAPACITY",
                ["autodesk.spec.aec.energy:thermalResistance"] = "HVAC_THERMAL_RESISTANCE",
                ["autodesk.spec.aec.energy:thermalMass"] = "HVAC_THERMAL_MASS",
                ["autodesk.spec.aec.energy:thermalConductivity"] = "HVAC_THERMAL_CONDUCTIVITY",
                ["autodesk.spec.aec.energy:thermalGradientCoefficientForMoistureCapacity"] = "HVAC_THERMAL_GRADIENT_COEFFICIENT_FOR_MOISTURE_CAPACITY",
                ["autodesk.spec.aec.energy:specificHeat"] = "HVAC_SPECIFIC_HEAT",
                ["autodesk.spec.aec.energy:specificHeatOfVaporization"] = "HVAC_SPECIFIC_HEAT_OF_VAPORIZATION",
                ["autodesk.spec.aec.energy:permeability"] = "HVAC_PERMEABILITY",

                // Piping
                ["autodesk.spec.aec.piping:flow"] = "PIPING_FLOW",
                ["autodesk.spec.aec.piping:velocity"] = "PIPING_VELOCITY",
                ["autodesk.spec.aec.piping:pressure"] = "PIPING_PRESSURE",
                ["autodesk.spec.aec.piping:temperature"] = "PIPING_TEMPERATURE",
                ["autodesk.spec.aec.piping:temperatureDifference"] = "PIPING_TEMPERATURE_DIFFERENCE",
                ["autodesk.spec.aec.piping:pipeSize"] = "PIPE_SIZE",
                ["autodesk.spec.aec.piping:pipeDimension"] = "PIPE_DIMENSION",
                ["autodesk.spec.aec.piping:pipeInsulationThickness"] = "PIPE_INSULATION_THICKNESS",
                ["autodesk.spec.aec.piping:pipeMassPerUnitLength"] = "PIPE_MASS_PER_UNIT_LENGTH",
                ["autodesk.spec.aec.piping:slope"] = "PIPING_SLOPE",
                ["autodesk.spec.aec.piping:density"] = "PIPING_DENSITY",
                ["autodesk.spec.aec.piping:viscosity"] = "PIPING_VISCOSITY",
                ["autodesk.spec.aec.piping:friction"] = "PIPING_FRICTION",
                ["autodesk.spec.aec.piping:roughness"] = "PIPING_ROUGHNESS",
                ["autodesk.spec.aec.piping:volume"] = "PIPING_VOLUME",
                ["autodesk.spec.aec.piping:mass"] = "PIPE_MASS",
                ["autodesk.spec.aec.piping:massPerTime"] = "PIPING_MASS_PER_TIME",

                // Electrical
                ["autodesk.spec.aec.electrical:current"] = "ELECTRICAL_CURRENT",
                ["autodesk.spec.aec.electrical:potential"] = "ELECTRICAL_POTENTIAL",
                ["autodesk.spec.aec.electrical:frequency"] = "ELECTRICAL_FREQUENCY",
                ["autodesk.spec.aec.electrical:illuminance"] = "ELECTRICAL_ILLUMINANCE",
                ["autodesk.spec.aec.electrical:luminousFlux"] = "ELECTRICAL_LUMINOUS_FLUX",
                ["autodesk.spec.aec.electrical:luminousIntensity"] = "ELECTRICAL_LUMINOUS_INTENSITY",
                ["autodesk.spec.aec.electrical:luminance"] = "ELECTRICAL_LUMINANCE",
                ["autodesk.spec.aec.electrical:efficacy"] = "ELECTRICAL_EFFICACY",
                ["autodesk.spec.aec.electrical:wattage"] = "ELECTRICAL_WATTAGE",
                ["autodesk.spec.aec.electrical:colorTemperature"] = "COLOR_TEMPERATURE",
                ["autodesk.spec.aec.electrical:power"] = "ELECTRICAL_POWER",
                ["autodesk.spec.aec.electrical:apparentPower"] = "ELECTRICAL_APPARENT_POWER",
                ["autodesk.spec.aec.electrical:apparentPowerDensity"] = "ELECTRICAL_APPARENT_POWER_DENSITY",
                ["autodesk.spec.aec.electrical:powerDensity"] = "ELECTRICAL_POWER_DENSITY",
                ["autodesk.spec.aec.electrical:powerPerLength"] = "ELECTRICAL_POWER_PER_LENGTH",
                ["autodesk.spec.aec.electrical:temperature"] = "ELECTRICAL_TEMPERATURE",
                ["autodesk.spec.aec.electrical:temperatureDifference"] = "ELECTRICAL_TEMPERATURE_DIFFERENCE",
                ["autodesk.spec.aec.electrical:resistivity"] = "ELECTRICAL_RESISTIVITY",
                ["autodesk.spec.aec.electrical:cableTraySize"] = "CABLETRAY_SIZE",
                ["autodesk.spec.aec.electrical:conduitSize"] = "CONDUIT_SIZE",
                ["autodesk.spec.aec.electrical:wireDiameter"] = "WIRE_SIZE",
                ["autodesk.spec.aec.electrical:demandFactor"] = "ELECTRICAL_DEMAND_FACTOR",
                ["autodesk.spec.aec.electrical:costRateEnergy"] = "ELECTRICAL_COST_RATE_ENERGY",
                ["autodesk.spec.aec.electrical:costRatePower"] = "ELECTRICAL_COST_RATE_POWER",
                ["autodesk.spec.aec.electrical:numberOfPoles"] = "NOOFPOLES",
                ["autodesk.spec.aec.infrastructure:stationing"] = "STATIONING",
                ["autodesk.spec.aec.infrastructure:stationingInterval"] = "STATIONING_INTERVAL"
            };

        private static readonly Dictionary<string, string> FopAliasToCanonical =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["FILLPATTERN"] = "FILL_PATTERN",
                ["DECIMAL_SHEET_LENGTH"] = "PEN SIZE",
                ["SHEET_LENGTH"] = "PAPER LENGTH",
                ["TIME"] = "TIMEINTERVAL",
                ["CABLE_TRAY_SIZE"] = "CABLETRAY_SIZE",
                ["PIPING_MASS"] = "PIPE_MASS",
                ["DISPLACEMENT"] = "DISPLACEMENT/DEFLECTION",
                ["SURFACE_AREA_PER_UNIT_LENGTH"] = "SURFACE_AREA",
                ["STRUCTURAL_VELOCITY"] = "VELOCITY"
            };

        private static readonly Dictionary<string, string> FopTypeToStorageType =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["TEXT"] = "String",
                ["MULTILINETEXT"] = "String",
                ["URL"] = "String",

                ["INTEGER"] = "Integer",
                ["YESNO"] = "Integer",
                ["NOOFPOLES"] = "Integer",

                // Strictly distinct ElementId parameter types (MATERIAL != IMAGE != LOADCLASSIFICATION != FILL_PATTERN != FAMILYTYPE != FIXTUREUNIT)
                ["MATERIAL"] = "ElementId",
                ["IMAGE"] = "ElementId",
                ["FAMILYTYPE"] = "ElementId",
                ["LOADCLASSIFICATION"] = "ElementId",
                ["FILL_PATTERN"] = "ElementId",
                ["FILLPATTERN"] = "ElementId",
                ["FIXTUREUNIT"] = "ElementId",

                ["NUMBER"] = "Double",
                ["LENGTH"] = "Double",
                ["AREA"] = "Double",
                ["VOLUME"] = "Double",
                ["ANGLE"] = "Double",
                ["SITE_ANGLE"] = "Double",
                ["SLOPE"] = "Double",
                ["CURRENCY"] = "Double",
                ["MASS"] = "Double",
                ["MASS_DENSITY"] = "Double",
                ["MASS_PER_UNIT_AREA"] = "Double",
                ["MASS_PER_UNIT_LENGTH"] = "Double",
                ["MASS_EQUIVALENT"] = "Double",
                ["MASS_EQUIVALENT_PER_UNIT_AREA"] = "Double",
                ["MASS_EQUIVALENT_PER_UNIT_LENGTH"] = "Double",
                ["MASS_EQUIVALENT_PER_UNIT_MASS"] = "Double",
                ["MASS_EQUIVALENT_PER_UNIT_POWER"] = "Double",
                ["MASS_EQUIVALENT_PER_UNIT_VOLUME"] = "Double",
                ["SPEED"] = "Double",
                ["TIMEINTERVAL"] = "Double",
                ["TIME"] = "Double",
                ["DISTANCE"] = "Double",
                ["ROTATION_ANGLE"] = "Double",
                ["PAPER LENGTH"] = "Double",
                ["SHEET_LENGTH"] = "Double",
                ["PEN SIZE"] = "Double",
                ["DECIMAL_SHEET_LENGTH"] = "Double",
                ["COST_PER_AREA"] = "Double",
                ["REINFORCEMENT_LENGTH"] = "Double",
                ["BAR_DIAMETER"] = "Double",
                ["REINFORCEMENT_AREA"] = "Double",
                ["REINFORCEMENT_AREA_PER_UNIT_LENGTH"] = "Double",
                ["REINFORCEMENT_VOLUME"] = "Double",
                ["REINFORCEMENT_SPACING"] = "Double",
                ["REINFORCEMENT_COVER"] = "Double",
                ["FORCE"] = "Double",
                ["FORCE_SCALE"] = "Double",
                ["LINEAR_FORCE"] = "Double",
                ["LINEAR_FORCE_SCALE"] = "Double",
                ["AREA_FORCE"] = "Double",
                ["AREA_FORCE_SCALE"] = "Double",
                ["MOMENT"] = "Double",
                ["MOMENT_SCALE"] = "Double",
                ["LINEAR_MOMENT"] = "Double",
                ["LINEAR_MOMENT_SCALE"] = "Double",
                ["STRESS"] = "Double",
                ["UNIT_WEIGHT"] = "Double",
                ["WEIGHT"] = "Double",
                ["WEIGHT_PER_UNIT_LENGTH"] = "Double",
                ["DISPLACEMENT/DEFLECTION"] = "Double",
                ["DISPLACEMENT"] = "Double",
                ["ROTATION"] = "Double",
                ["PERIOD"] = "Double",
                ["PULSATION"] = "Double",
                ["STRUCTURAL_FREQUENCY"] = "Double",
                ["VELOCITY"] = "Double",
                ["STRUCTURAL_VELOCITY"] = "Double",
                ["ACCELERATION"] = "Double",
                ["ENERGY"] = "Double",
                ["CRACK_WIDTH"] = "Double",
                ["SECTION_DIMENSION"] = "Double",
                ["SECTION_PROPERTY"] = "Double",
                ["SECTION_AREA"] = "Double",
                ["SECTION_MODULUS"] = "Double",
                ["MOMENT_OF_INERTIA"] = "Double",
                ["WARPING_CONSTANT"] = "Double",
                ["THERMAL_EXPANSION_COEFFICIENT"] = "Double",
                ["SURFACE_AREA"] = "Double",
                ["SURFACE_AREA_PER_UNIT_LENGTH"] = "Double",
                ["POINT_SPRING_COEFFICIENT"] = "Double",
                ["LINEAR_SPRING_COEFFICIENT"] = "Double",
                ["AREA_SPRING_COEFFICIENT"] = "Double",
                ["ROTATIONAL_POINT_SPRING_COEFFICIENT"] = "Double",
                ["ROTATIONAL_LINEAR_SPRING_COEFFICIENT"] = "Double",
                ["HVAC_AIR_FLOW"] = "Double",
                ["HVAC_AIRFLOW_DENSITY"] = "Double",
                ["HVAC_AIRFLOW_DIVIDED_BY_COOLING_LOAD"] = "Double",
                ["HVAC_AIRFLOW_DIVIDED_BY_VOLUME"] = "Double",
                ["HVAC_ANGULAR_SPEED"] = "Double",
                ["HVAC_AREA_DIVIDED_BY_COOLING_LOAD"] = "Double",
                ["HVAC_AREA_DIVIDED_BY_HEATING_LOAD"] = "Double",
                ["HVAC_VELOCITY"] = "Double",
                ["HVAC_PRESSURE"] = "Double",
                ["HVAC_TEMPERATURE"] = "Double",
                ["HVAC_TEMPERATURE_DIFFERENCE"] = "Double",
                ["HVAC_POWER"] = "Double",
                ["HVAC_POWER_DENSITY"] = "Double",
                ["HVAC_POWER_PER_FLOW"] = "Double",
                ["HVAC_FLOW_PER_POWER"] = "Double",
                ["HVAC_DENSITY"] = "Double",
                ["HVAC_DIFFUSIVITY"] = "Double",
                ["HVAC_FRICTION"] = "Double",
                ["HVAC_DUCT_SIZE"] = "Double",
                ["HVAC_DUCT_INSULATION_THICKNESS"] = "Double",
                ["HVAC_DUCT_LINING_THICKNESS"] = "Double",
                ["HVAC_CROSS_SECTION"] = "Double",
                ["HVAC_ROUGHNESS"] = "Double",
                ["HVAC_VISCOSITY"] = "Double",
                ["HVAC_COOLING_LOAD"] = "Double",
                ["HVAC_COOLING_LOAD_DIVIDED_BY_AREA"] = "Double",
                ["HVAC_COOLING_LOAD_DIVIDED_BY_VOLUME"] = "Double",
                ["HVAC_HEATING_LOAD"] = "Double",
                ["HVAC_HEATING_LOAD_DIVIDED_BY_AREA"] = "Double",
                ["HVAC_HEATING_LOAD_DIVIDED_BY_VOLUME"] = "Double",
                ["HVAC_HEAT_GAIN"] = "Double",
                ["HVAC_FACTOR"] = "Double",
                ["HVAC_MASS_PER_TIME"] = "Double",
                ["HVAC_SLOPE"] = "Double",
                ["HVAC_ENERGY"] = "Double",
                ["HVAC_HEAT_CAPACITY_PER_AREA"] = "Double",
                ["HVAC_COEFFICIENT_OF_HEAT_TRANSFER"] = "Double",
                ["HVAC_ISOTHERMAL_MOISTURE_CAPACITY"] = "Double",
                ["HVAC_THERMAL_RESISTANCE"] = "Double",
                ["HVAC_THERMAL_MASS"] = "Double",
                ["HVAC_THERMAL_CONDUCTIVITY"] = "Double",
                ["HVAC_THERMAL_GRADIENT_COEFFICIENT_FOR_MOISTURE_CAPACITY"] = "Double",
                ["HVAC_SPECIFIC_HEAT"] = "Double",
                ["HVAC_SPECIFIC_HEAT_OF_VAPORIZATION"] = "Double",
                ["HVAC_PERMEABILITY"] = "Double",
                ["PIPING_FLOW"] = "Double",
                ["PIPING_VELOCITY"] = "Double",
                ["PIPING_PRESSURE"] = "Double",
                ["PIPING_TEMPERATURE"] = "Double",
                ["PIPING_TEMPERATURE_DIFFERENCE"] = "Double",
                ["PIPE_SIZE"] = "Double",
                ["PIPE_DIMENSION"] = "Double",
                ["PIPE_INSULATION_THICKNESS"] = "Double",
                ["PIPE_MASS_PER_UNIT_LENGTH"] = "Double",
                ["PIPING_SLOPE"] = "Double",
                ["PIPING_DENSITY"] = "Double",
                ["PIPING_VISCOSITY"] = "Double",
                ["PIPING_FRICTION"] = "Double",
                ["PIPING_ROUGHNESS"] = "Double",
                ["PIPING_VOLUME"] = "Double",
                ["PIPE_MASS"] = "Double",
                ["PIPING_MASS"] = "Double",
                ["PIPING_MASS_PER_TIME"] = "Double",
                ["ELECTRICAL_CURRENT"] = "Double",
                ["ELECTRICAL_POTENTIAL"] = "Double",
                ["ELECTRICAL_FREQUENCY"] = "Double",
                ["ELECTRICAL_ILLUMINANCE"] = "Double",
                ["ELECTRICAL_LUMINOUS_FLUX"] = "Double",
                ["ELECTRICAL_LUMINOUS_INTENSITY"] = "Double",
                ["ELECTRICAL_LUMINANCE"] = "Double",
                ["ELECTRICAL_EFFICACY"] = "Double",
                ["ELECTRICAL_WATTAGE"] = "Double",
                ["COLOR_TEMPERATURE"] = "Double",
                ["ELECTRICAL_POWER"] = "Double",
                ["ELECTRICAL_APPARENT_POWER"] = "Double",
                ["ELECTRICAL_APPARENT_POWER_DENSITY"] = "Double",
                ["ELECTRICAL_POWER_DENSITY"] = "Double",
                ["ELECTRICAL_POWER_PER_LENGTH"] = "Double",
                ["ELECTRICAL_TEMPERATURE"] = "Double",
                ["ELECTRICAL_TEMPERATURE_DIFFERENCE"] = "Double",
                ["ELECTRICAL_RESISTIVITY"] = "Double",
                ["CABLETRAY_SIZE"] = "Double",
                ["CABLE_TRAY_SIZE"] = "Double",
                ["CONDUIT_SIZE"] = "Double",
                ["WIRE_SIZE"] = "Double",
                ["ELECTRICAL_DEMAND_FACTOR"] = "Double",
                ["ELECTRICAL_COST_RATE_ENERGY"] = "Double",
                ["ELECTRICAL_COST_RATE_POWER"] = "Double",
                ["STATIONING"] = "Double",
                ["STATIONING_INTERVAL"] = "Double"
            };

        public static string NormalizeFopDataType(string? rawDataType)
        {
            if (string.IsNullOrWhiteSpace(rawDataType))
            {
                return string.Empty;
            }
            string upper = rawDataType!.Trim().ToUpperInvariant();
            return FopAliasToCanonical.TryGetValue(upper, out var canonical) ? canonical : upper;
        }

        public static bool IsFamilyTypeClassTag(ushort classTag, int? revitYear = null)
        {
            if (revitYear.HasValue)
            {
                if (RevitVersionProfileRegistry.TryGetProfile(revitYear.Value, out var prof) && prof != null)
                {
                    return prof.IsFamilyTypeClassTag(classTag);
                }
                return false;
            }

            foreach (var p in RevitVersionProfileRegistry.GetAllProfiles())
            {
                if (p.IsFamilyTypeClassTag(classTag))
                {
                    return true;
                }
            }
            return false;
        }

        public static bool IsFixtureUnitClassTag(ushort classTag, int? revitYear = null)
        {
            if (revitYear.HasValue)
            {
                if (RevitVersionProfileRegistry.TryGetProfile(revitYear.Value, out var prof) && prof != null)
                {
                    return prof.IsFixtureUnitClassTag(classTag);
                }
                return false;
            }

            foreach (var p in RevitVersionProfileRegistry.GetAllProfiles())
            {
                if (p.IsFixtureUnitClassTag(classTag))
                {
                    return true;
                }
            }
            return false;
        }

        public static (string FopDataType, string StorageType) ResolveBinaryClassTag(ushort classTag)
            => ResolveBinaryClassTag(classTag, null);

        public static (string FopDataType, string StorageType) ResolveBinaryClassTag(ushort classTag, int? revitYear)
        {
            if (revitYear.HasValue)
            {
                if (RevitVersionProfileRegistry.TryGetProfile(revitYear.Value, out var prof) &&
                    prof != null &&
                    prof.TryResolveClassTag(classTag, out var verFopType))
                {
                    string canonical = NormalizeFopDataType(verFopType);
                    return (canonical, ResolveFopStorageType(canonical));
                }
                return ($"UNKNOWN:revit.class:0x{classTag:x4}", "Unknown");
            }

            foreach (var prof in RevitVersionProfileRegistry.GetAllProfiles())
            {
                if (prof.TryResolveClassTag(classTag, out var fopType))
                {
                    string canonical = NormalizeFopDataType(fopType);
                    return (canonical, ResolveFopStorageType(canonical));
                }
            }
            return ($"UNKNOWN:revit.class:0x{classTag:x4}", "Unknown");
        }

        public static (string FopDataType, string StorageType) ResolveLegacyUnitType(uint unitTypeCode, int? revitYear = 2020)
        {
            if (revitYear.HasValue &&
                RevitVersionProfileRegistry.TryGetProfile(revitYear.Value, out var prof) &&
                prof?.LegacyUnitTypeMap != null &&
                prof.LegacyUnitTypeMap.TryGetValue(unitTypeCode, out var fopType))
            {
                string canonical = NormalizeFopDataType(fopType);
                return (canonical, ResolveFopStorageType(canonical));
            }
            return ($"UNKNOWN:revit.unittype:{unitTypeCode}", "Unknown");
        }

        public static (string FopDataType, string StorageType) ResolveForgeSpecToFopType(string forgeSpecId)
        {
            if (string.IsNullOrWhiteSpace(forgeSpecId))
            {
                return ("UNKNOWN:", "Unknown");
            }
            var cleaned = forgeSpecId.Trim();
            var baseId = VersionSuffixRegex.Replace(cleaned, string.Empty);
            if (ForgePrefixToFopType.TryGetValue(baseId, out var fopType))
            {
                return (fopType, ResolveFopStorageType(fopType));
            }
            return ($"UNKNOWN:{cleaned}", "Unknown");
        }

        public static string ResolveFopStorageType(string? fopDataType)
        {
            if (string.IsNullOrWhiteSpace(fopDataType))
            {
                return "Unknown";
            }
            string upper = fopDataType!.Trim().ToUpperInvariant();
            if (FopTypeToStorageType.TryGetValue(upper, out var st))
            {
                return st;
            }
            string canonical = NormalizeFopDataType(upper);
            return FopTypeToStorageType.TryGetValue(canonical, out var st2) ? st2 : "Unknown";
        }
    }
}
